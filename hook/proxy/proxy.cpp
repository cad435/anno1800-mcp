// Anno1800Mcp Proxy-python35.dll (Stufe 1, ohne Spiel-Hooks).
//
// - Alle 1369 Exporte werden per /export-Pragma (python35_forward.h) an python35_orig.dll (die Original-DLL) weitergeleitet.
// - Beim Laden startet ein eigener Thread: Log + Named Pipe \\.\pipe\anno1800mcp für die Anno1800Mcp-App.
// - Pipe-Befehle (eine Zeile pro Nachricht, nur lesend):
//     ping                   -> ok pid=<n> base=<hex> size=<n> ts=<n> text=<hex>-<hex>
//     read <hexaddr> <len>   -> ok <hexbytes>   (max. 64 KiB, nur lesbarer Speicher)
//     ptr <hexaddr>          -> ok <hex>        (8-Byte-Zeiger)
//     objects <hexoffset>    -> ok count=..     (Spielobjekte mit vtable = Exe-Basis + offset → mcp-bridge\objects.bin)
//     world                  -> ok objects=.. sessions=.. railAreas=..  (Gebäude + Raster aller Sessions +
//                               Schienen aller Areas in einem Durchlauf → mcp-bridge\world.bin, Format: DumpWorld)
// Muster: xforce/anno1800-mod-loader (Proxy-Einstieg). Nichts am Spiel wird verändert.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlobj.h>
#include <share.h>

#include "python35_forward.h"

#include <algorithm>
#include <atomic>
#include <cstring>
#include <cstdio>
#include <cstdint>
#include <mutex>
#include <string>
#include <vector>

namespace mcp {

constexpr const wchar_t* kPipeName = L"\\\\.\\pipe\\anno1800mcp";
constexpr const char* kVersion = "0.5.0";
constexpr size_t kMaxRead = 64 * 1024;

// ---------------------------------------------------------------------------
class Logger {
public:
    static Logger& Get() { static Logger l; return l; }

    void Write(const char* fmt, ...) {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!file_) return;
        SYSTEMTIME t; GetLocalTime(&t);
        std::fprintf(file_, "%02d:%02d:%02d.%03d  ", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
        va_list args; va_start(args, fmt);
        std::vfprintf(file_, fmt, args);
        va_end(args);
        std::fputc('\n', file_);
        std::fflush(file_);
    }

    ~Logger() { if (file_) std::fclose(file_); }

private:
    Logger() {
        wchar_t docs[MAX_PATH]{};
        if (FAILED(SHGetFolderPathW(nullptr, CSIDL_PERSONAL, nullptr, 0, docs))) return;
        std::wstring dir = std::wstring(docs) + L"\\Anno 1800\\mcp-bridge";
        CreateDirectoryW(dir.c_str(), nullptr);
        dir_ = dir;
        // _SH_DENYNO: Log bleibt während des Spiels lesbar.
        file_ = _wfsopen((dir + L"\\hook.log").c_str(), L"w", _SH_DENYNO);
    }
    std::mutex mutex_;
    FILE* file_ = nullptr;
    std::wstring dir_;

public:
    const std::wstring& Dir() const { return dir_; }
};

#define LOG(...) ::mcp::Logger::Get().Write(__VA_ARGS__)

// ---------------------------------------------------------------------------
struct ModuleInfo {
    uintptr_t base = 0;
    uint32_t size = 0;
    uint32_t timestamp = 0;
    uintptr_t textBegin = 0, textEnd = 0;

    static ModuleInfo OfMainExe() {
        ModuleInfo m;
        auto base = reinterpret_cast<uintptr_t>(GetModuleHandleW(nullptr));
        auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
        auto nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
        m.base = base;
        m.size = nt->OptionalHeader.SizeOfImage;
        m.timestamp = nt->FileHeader.TimeDateStamp;
        auto sec = IMAGE_FIRST_SECTION(nt);
        for (unsigned i = 0; i < nt->FileHeader.NumberOfSections; ++i, ++sec) {
            if (std::memcmp(sec->Name, ".text", 5) == 0) {
                m.textBegin = base + sec->VirtualAddress;
                m.textEnd = m.textBegin + sec->Misc.VirtualSize;
            }
        }
        return m;
    }
};

// Speicher sicher kopieren (nur lesbare Seiten, Zugriffsfehler abfangen).
static bool IsReadable(const void* p, size_t n) {
    auto addr = reinterpret_cast<uintptr_t>(p);
    const uintptr_t end = addr + n;
    while (addr < end) {
        MEMORY_BASIC_INFORMATION mbi{};
        if (!VirtualQuery(reinterpret_cast<void*>(addr), &mbi, sizeof(mbi))) return false;
        if (mbi.State != MEM_COMMIT) return false;
        const DWORD prot = mbi.Protect & 0xFF;
        if (prot == PAGE_NOACCESS || (mbi.Protect & PAGE_GUARD)) return false;
        addr = reinterpret_cast<uintptr_t>(mbi.BaseAddress) + mbi.RegionSize;
    }
    return true;
}

static bool SafeCopy(void* dst, const void* src, size_t n) {
    if (!IsReadable(src, n)) return false;
    __try {
        std::memcpy(dst, src, n);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

// ---------------------------------------------------------------------------
// Objekt-Scan: privaten RW-Speicher nach dem vtable-Wert der Spielobjekte durchsuchen.
// Layout (siehe docs/Hook_Konzept.md): +0x08 GUID, +0x28 OID, +0x40 x, +0x44 Höhe, +0x48 z, +0x4C Drehung.
#pragma pack(push, 1)
struct ObjectRecord {
    uint64_t oid;
    uint64_t addr;
    uint32_t guid;
    float x, y, z, rot;
};
#pragma pack(pop)
static_assert(sizeof(ObjectRecord) == 36, "ObjectRecord");

// Scannt einen Speicherbereich; Zugriffsfehler (Seite inzwischen freigegeben) beenden nur diesen Bereich.
static size_t ScanRange(uintptr_t begin, size_t size, uint64_t vtable, ObjectRecord* out, size_t capacity) {
    size_t n = 0;
    __try {
        const uintptr_t end = begin + size - 0x50;
        for (uintptr_t a = begin; a <= end && n < capacity; a += 8) {
            if (*reinterpret_cast<const uint64_t*>(a) != vtable) continue;
            ObjectRecord& r = out[n];
            r.addr = a;
            r.guid = *reinterpret_cast<const uint32_t*>(a + 0x08);
            r.oid = *reinterpret_cast<const uint64_t*>(a + 0x28);
            r.x = *reinterpret_cast<const float*>(a + 0x40);
            r.y = *reinterpret_cast<const float*>(a + 0x44);
            r.z = *reinterpret_cast<const float*>(a + 0x48);
            r.rot = *reinterpret_cast<const float*>(a + 0x4C);
            if (r.guid != 0 && r.oid != 0) ++n;
        }
    } __except (EXCEPTION_EXECUTE_HANDLER) {
    }
    return n;
}

// Schreibt alle gefundenen Objekte nach <mcp-bridge>\objects.bin (Kopf: "AOBJ", u32 Anzahl, dann Records).
static std::string ScanObjects(uint64_t vtable) {
    const DWORD t0 = GetTickCount();
    std::vector<ObjectRecord> all;
    all.reserve(200000);
    std::vector<ObjectRecord> chunk(1 << 16);
    uintptr_t addr = 0;
    MEMORY_BASIC_INFORMATION mbi{};
    size_t regions = 0, bytes = 0;
    while (VirtualQuery(reinterpret_cast<void*>(addr), &mbi, sizeof(mbi))) {
        const uintptr_t base = reinterpret_cast<uintptr_t>(mbi.BaseAddress);
        const DWORD prot = mbi.Protect & 0xFF;
        if (mbi.State == MEM_COMMIT && mbi.Type == MEM_PRIVATE && !(mbi.Protect & PAGE_GUARD)
            && (prot == PAGE_READWRITE || prot == PAGE_EXECUTE_READWRITE) && mbi.RegionSize >= 0x50) {
            ++regions;
            bytes += mbi.RegionSize;
            size_t n = ScanRange(base, mbi.RegionSize, vtable, chunk.data(), chunk.size());
            all.insert(all.end(), chunk.begin(), chunk.begin() + n);
        }
        addr = base + mbi.RegionSize;
        if (addr >= 0x7FFFFFFFFFFFull) break;
    }
    const std::wstring path = Logger::Get().Dir() + L"\\objects.bin";
    FILE* f = _wfsopen(path.c_str(), L"wb", _SH_DENYNO);
    if (!f) return "err cannot write objects.bin";
    const uint32_t count = static_cast<uint32_t>(all.size());
    std::fwrite("AOBJ", 1, 4, f);
    std::fwrite(&count, 4, 1, f);
    std::fwrite(all.data(), sizeof(ObjectRecord), all.size(), f);
    std::fclose(f);
    char out[256];
    std::snprintf(out, sizeof(out), "ok count=%u regions=%zu mb=%zu ms=%lu", count, regions, bytes >> 20, GetTickCount() - t0);
    LOG("objects: %s", out + 3);
    return out;
}

// ---------------------------------------------------------------------------
// Hilfen für Speicherscans: alle privaten RW-Regionen durchlaufen.
template <typename Fn>
static void ForEachRwRegion(Fn&& fn) {
    uintptr_t addr = 0;
    MEMORY_BASIC_INFORMATION mbi{};
    while (VirtualQuery(reinterpret_cast<void*>(addr), &mbi, sizeof(mbi))) {
        const uintptr_t base = reinterpret_cast<uintptr_t>(mbi.BaseAddress);
        const DWORD prot = mbi.Protect & 0xFF;
        if (mbi.State == MEM_COMMIT && mbi.Type == MEM_PRIVATE && !(mbi.Protect & PAGE_GUARD)
            && (prot == PAGE_READWRITE || prot == PAGE_EXECUTE_READWRITE) && mbi.RegionSize >= 0x200) {
            fn(base, static_cast<size_t>(mbi.RegionSize), reinterpret_cast<uintptr_t>(mbi.AllocationBase));
        }
        addr = base + mbi.RegionSize;
        if (addr >= 0x7FFFFFFFFFFFull) break;
    }
}

static FILE* OpenBridgeFile(const wchar_t* name) {
    const std::wstring path = Logger::Get().Dir() + L"\\" + name;
    return _wfsopen(path.c_str(), L"wb", _SH_DENYNO);
}

// ---------------------------------------------------------------------------
// Welt-Abzug (deterministisch, docs/Hook_Konzept.md): ein Durchlauf über den privaten RW-Speicher nach den exakten
// vtable-Werten von Gebäuden, OMT (Raster je Session) und ONX (Area mit Schienenmenge), danach Feldprüfungen.
// Offsets gelten nur für die Exe mit TimeDateStamp kExeTimestamp; andere Versionen werden abgelehnt.
constexpr uint32_t kExeTimestamp = 1731334369;
constexpr uint64_t kVtBuilding = 0x510A730;  // Spielobjekt: +0x08 GUID, +0x28 OID, +0x40 x, +0x44 y, +0x48 z, +0x4C Drehung
constexpr uint64_t kVtOMT = 0x5072B88;       // +0x30 -> OOC, +0x98 -> Rasterdeskriptor
constexpr uint64_t kVtOOC = 0x5070C00;       // +0x08 u32 Session-GUID, +0x0C u16 Session-ID
constexpr uint64_t kVtONX = 0x5070C50;       // +0x08 u16 AreaID, +0x108 -> QQU
constexpr uint64_t kVtQQU = 0x50D24D0;       // +0x70 Anfang, +0x80 Ende eines Arrays aus 24-Byte-Schienen-Slots

#pragma pack(push, 1)
struct GridDescriptor {
    uint32_t width, blocksPerRow, height, pad;
    uint64_t begin, end, cap;
};
struct RailSlot {
    int32_t x, z;
    int16_t sx, sz;
    uint16_t mark1, mark2;  // 0xFFFF, 0xFF7F bei belegten Slots
    uint32_t zero, flags;
};
struct RailTile {
    int32_t x, z;
    uint32_t flags;
};
#pragma pack(pop)
static_assert(sizeof(GridDescriptor) == 0x28, "GridDescriptor");
static_assert(sizeof(RailSlot) == 24, "RailSlot");

struct WorldHits {
    std::vector<ObjectRecord> objects;
    std::vector<uintptr_t> omts, onxs;
};

static void ScanWorldRange(uintptr_t begin, size_t size, uint64_t vtBuilding, uint64_t vtOMT, uint64_t vtONX, WorldHits& out) {
    __try {
        const uintptr_t end = begin + size - 0x50;
        for (uintptr_t a = begin; a <= end; a += 8) {
            const uint64_t v = *reinterpret_cast<const uint64_t*>(a);
            if (v == vtBuilding) {
                ObjectRecord r;
                r.addr = a;
                r.guid = *reinterpret_cast<const uint32_t*>(a + 0x08);
                r.oid = *reinterpret_cast<const uint64_t*>(a + 0x28);
                r.x = *reinterpret_cast<const float*>(a + 0x40);
                r.y = *reinterpret_cast<const float*>(a + 0x44);
                r.z = *reinterpret_cast<const float*>(a + 0x48);
                r.rot = *reinterpret_cast<const float*>(a + 0x4C);
                if (r.guid != 0 && r.oid != 0) out.objects.push_back(r);
            } else if (v == vtOMT) {
                out.omts.push_back(a);
            } else if (v == vtONX) {
                out.onxs.push_back(a);
            }
        }
    } __except (EXCEPTION_EXECUTE_HANDLER) {
    }
}

template <typename T>
static bool ReadAt(uintptr_t addr, T& out) { return SafeCopy(&out, reinterpret_cast<const void*>(addr), sizeof(T)); }

struct SessionGrid {
    uint16_t sessionId = 0;
    uint32_t guid = 0, width = 0, height = 0, blocksPerRow = 0;
    std::vector<uint32_t> blockIndex;
    std::vector<uint8_t> tiles;  // 256 Bytes je Block, Reihenfolge wie blockIndex
};

static bool ReadSessionGrid(uintptr_t omt, uintptr_t exeBase, SessionGrid& g) {
    uint64_t vt = 0, ooc = 0, desc = 0;
    if (!ReadAt(omt, vt) || vt != exeBase + kVtOMT) return false;
    if (!ReadAt(omt + 0x30, ooc) || !ReadAt(ooc, vt) || vt != exeBase + kVtOOC) return false;
    if (!ReadAt(ooc + 0x08, g.guid) || !ReadAt(ooc + 0x0C, g.sessionId)) return false;
    GridDescriptor d{};
    if (!ReadAt(omt + 0x98, desc) || !ReadAt(desc, d)) return false;
    if (d.width == 0 || d.width != d.blocksPerRow * 16 || d.height % 16 != 0 || d.width > 8192 || d.height > 8192) return false;
    if (d.begin > d.end || d.end > d.cap || (d.end - d.begin) / 8 != uint64_t(d.blocksPerRow) * (d.height / 16)) return false;
    std::vector<uint64_t> table(static_cast<size_t>((d.end - d.begin) / 8));
    if (!SafeCopy(table.data(), reinterpret_cast<const void*>(d.begin), table.size() * 8)) return false;
    g.width = d.width; g.height = d.height; g.blocksPerRow = d.blocksPerRow;
    uint8_t block[256];
    for (size_t i = 0; i < table.size(); ++i) {
        if (!table[i]) continue;
        if (!SafeCopy(block, reinterpret_cast<const void*>(table[i]), sizeof(block))) return false;
        g.blockIndex.push_back(static_cast<uint32_t>(i));
        g.tiles.insert(g.tiles.end(), block, block + sizeof(block));
    }
    return true;
}

static bool ReadAreaRails(uintptr_t onx, uintptr_t exeBase, uint16_t& areaId, std::vector<RailTile>& out) {
    uint64_t vt = 0, qqu = 0, begin = 0, end = 0;
    if (!ReadAt(onx, vt) || vt != exeBase + kVtONX || !ReadAt(onx + 0x08, areaId)) return false;
    if (!ReadAt(onx + 0x108, qqu) || !ReadAt(qqu, vt) || vt != exeBase + kVtQQU) return false;
    if (!ReadAt(qqu + 0x70, begin) || !ReadAt(qqu + 0x80, end)) return false;
    if (!begin || end <= begin || (end - begin) % sizeof(RailSlot) != 0 || end - begin > (1u << 24)) return false;
    std::vector<RailSlot> slots(static_cast<size_t>((end - begin) / sizeof(RailSlot)));
    if (!SafeCopy(slots.data(), reinterpret_cast<const void*>(begin), slots.size() * sizeof(RailSlot))) return false;
    for (const RailSlot& s : slots) {
        if (s.mark1 == 0xFFFF && s.mark2 == 0xFF7F && s.sx == s.x && s.sz == s.z) out.push_back(RailTile{s.x, s.z, s.flags});
    }
    return true;
}

// world.bin: "AWLD", u32 Version 1, u32 Exe-TimeDateStamp
//   u32 nObjects, ObjectRecord[nObjects] (36 Bytes, wie objects.bin)
//   u32 nSessions, je: u16 Session-ID, u16 0, u32 GUID, u32 Breite, u32 Höhe, u32 Blöcke/Zeile, u32 nBlöcke,
//                      nBlöcke × (u32 Tabellenindex, 256 Bytes Tiles)
//   u32 nAreas, je: u16 AreaID, u16 0, u32 nTiles, nTiles × (i32 x, i32 z, u32 Flags)
static std::string DumpWorld(const ModuleInfo& m) {
    if (m.timestamp != kExeTimestamp) return "err exe version unknown (layout only for ts=1731334369)";
    const DWORD t0 = GetTickCount();
    WorldHits hits;
    hits.objects.reserve(200000);
    const uint64_t vtB = m.base + kVtBuilding, vtO = m.base + kVtOMT, vtN = m.base + kVtONX;
    ForEachRwRegion([&](uintptr_t base, size_t size, uintptr_t) { ScanWorldRange(base, size, vtB, vtO, vtN, hits); });

    std::vector<SessionGrid> sessions;
    for (uintptr_t omt : hits.omts) {
        SessionGrid g;
        if (ReadSessionGrid(omt, m.base, g)) sessions.push_back(std::move(g));
    }
    std::vector<std::pair<uint16_t, std::vector<RailTile>>> rails;
    size_t railTiles = 0;
    for (uintptr_t onx : hits.onxs) {
        uint16_t aid = 0;
        std::vector<RailTile> tiles;
        if (ReadAreaRails(onx, m.base, aid, tiles) && !tiles.empty()) {
            railTiles += tiles.size();
            rails.emplace_back(aid, std::move(tiles));
        }
    }

    FILE* f = OpenBridgeFile(L"world.bin");
    if (!f) return "err cannot write world.bin";
    auto put32 = [&](uint32_t v) { std::fwrite(&v, 4, 1, f); };
    auto put16 = [&](uint16_t v) { std::fwrite(&v, 2, 1, f); };
    std::fwrite("AWLD", 1, 4, f);
    put32(1);
    put32(m.timestamp);
    put32(static_cast<uint32_t>(hits.objects.size()));
    std::fwrite(hits.objects.data(), sizeof(ObjectRecord), hits.objects.size(), f);
    put32(static_cast<uint32_t>(sessions.size()));
    for (const SessionGrid& g : sessions) {
        put16(g.sessionId); put16(0); put32(g.guid); put32(g.width); put32(g.height); put32(g.blocksPerRow);
        put32(static_cast<uint32_t>(g.blockIndex.size()));
        for (size_t i = 0; i < g.blockIndex.size(); ++i) {
            put32(g.blockIndex[i]);
            std::fwrite(g.tiles.data() + i * 256, 1, 256, f);
        }
    }
    put32(static_cast<uint32_t>(rails.size()));
    for (const auto& [aid, tiles] : rails) {
        put16(aid); put16(0); put32(static_cast<uint32_t>(tiles.size()));
        std::fwrite(tiles.data(), sizeof(RailTile), tiles.size(), f);
    }
    std::fclose(f);
    char out[200];
    std::snprintf(out, sizeof(out), "ok objects=%zu sessions=%zu (omt=%zu) railAreas=%zu railTiles=%zu areas=%zu ms=%lu",
        hits.objects.size(), sessions.size(), hits.omts.size(), rails.size(), railTiles, hits.onxs.size(), GetTickCount() - t0);
    LOG("world: %s", out + 3);
    return out;
}

// ---------------------------------------------------------------------------
class PipeServer {
public:
    explicit PipeServer(ModuleInfo module) : module_(module) {}

    void Run() {
        LOG("Pipe-Server startet: %ls", kPipeName);
        while (true) {
            HANDLE pipe = CreateNamedPipeW(kPipeName, PIPE_ACCESS_DUPLEX,
                PIPE_TYPE_MESSAGE | PIPE_READMODE_MESSAGE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                1, 1 << 20, 4096, 0, nullptr);
            if (pipe == INVALID_HANDLE_VALUE) {
                LOG("CreateNamedPipe fehlgeschlagen: %lu", GetLastError());
                Sleep(2000);
                continue;
            }
            if (ConnectNamedPipe(pipe, nullptr) || GetLastError() == ERROR_PIPE_CONNECTED) {
                Serve(pipe);
            }
            DisconnectNamedPipe(pipe);
            CloseHandle(pipe);
        }
    }

private:
    void Serve(HANDLE pipe) {
        char buf[4096];
        while (true) {
            DWORD got = 0;
            if (!ReadFile(pipe, buf, sizeof(buf) - 1, &got, nullptr) || got == 0) return;
            buf[got] = 0;
            std::string reply = Handle(buf);
            DWORD written = 0;
            if (!WriteFile(pipe, reply.data(), static_cast<DWORD>(reply.size()), &written, nullptr)) return;
        }
    }

    std::string Handle(const char* line) {
        char cmd[16]{};
        unsigned long long addr = 0, len = 0;
        const int n = sscanf_s(line, "%15s %llx %llu", cmd, (unsigned)sizeof(cmd), &addr, &len);
        if (n >= 1 && std::strcmp(cmd, "ping") == 0) {
            char out[256];
            std::snprintf(out, sizeof(out), "ok version=%s pid=%lu base=%llx size=%u ts=%u text=%llx-%llx",
                kVersion, GetCurrentProcessId(), (unsigned long long)module_.base, module_.size, module_.timestamp,
                (unsigned long long)module_.textBegin, (unsigned long long)module_.textEnd);
            return out;
        }
        if (n >= 2 && std::strcmp(cmd, "ptr") == 0) {
            uint64_t v = 0;
            if (!SafeCopy(&v, reinterpret_cast<void*>(addr), sizeof(v))) return "err unreadable";
            char out[64];
            std::snprintf(out, sizeof(out), "ok %llx", (unsigned long long)v);
            return out;
        }
        if (n >= 3 && std::strcmp(cmd, "read") == 0) {
            if (len == 0 || len > kMaxRead) return "err len";
            std::vector<uint8_t> data(static_cast<size_t>(len));
            if (!SafeCopy(data.data(), reinterpret_cast<void*>(addr), data.size())) return "err unreadable";
            static const char* hex = "0123456789abcdef";
            std::string out = "ok ";
            out.reserve(3 + data.size() * 2);
            for (uint8_t b : data) { out.push_back(hex[b >> 4]); out.push_back(hex[b & 15]); }
            return out;
        }
        if (n >= 1 && std::strcmp(cmd, "world") == 0) return DumpWorld(module_);
        if (n >= 2 && std::strcmp(cmd, "objects") == 0) {
            // objects <vtable-Offset relativ zur Exe-Basis, hex>
            return ScanObjects(static_cast<uint64_t>(module_.base) + addr);
        }
        return "err unknown command";
    }

    ModuleInfo module_;
};

static DWORD WINAPI Start(LPVOID) {
    const ModuleInfo m = ModuleInfo::OfMainExe();
    LOG("Anno1800Mcp-Proxy %s geladen. Exe base=%llx size=%u ts=%u .text=%llx-%llx",
        kVersion, (unsigned long long)m.base, m.size, m.timestamp,
        (unsigned long long)m.textBegin, (unsigned long long)m.textEnd);
    PipeServer server(m);
    server.Run();
    return 0;
}

} // namespace mcp

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(module);
        // Kein Pipe-/Dateizugriff unter dem Loader-Lock: nur Thread starten.
        if (HANDLE t = CreateThread(nullptr, 0, mcp::Start, nullptr, 0, nullptr)) CloseHandle(t);
    }
    return TRUE;
}
