-- MCP Lua Bridge: Datei-IPC zwischen Anno 1800 und der Anno1800Mcp-App.
--
-- Austauschordner: %USERPROFILE%\Documents\Anno 1800\mcp-bridge\ (legt die App an)
--   heartbeat.json  <- Bridge, ca. jede Sekunde (Spieltick ~100 ms)
--   request.lua     -> App: erste Zeile "--id=<n>", danach Lua-Code (Rückgabe per return)
--   response.json   <- Bridge: {"id":n,"ok":true,"result":...} oder {"id":n,"ok":false,"error":"..."}
--
-- Wird bei jedem SessionEnter ausgeführt; ein laufender Thread wird nicht doppelt gestartet.
--
-- Takt: normal ein Lua-Thread (system.start). Wirft irgendein Skript eine C++-Ausnahme (Log „LuaExceptionHandler:
-- bad function call", z. B. New Horizons beim Laden), laufen danach keine Lua-Threads mehr – Trigger-Skripte aber
-- schon. Dann übernimmt tick.lua (Timer-Trigger, Notbetrieb) und ruft B.step() auf. Anfragen und Jobs laufen deshalb
-- als eigene Coroutinen, die B.step() fortsetzt – egal, wer den Takt gibt.

local VERSION = "0.3.1"
local DIR = (os.getenv("USERPROFILE") or "C:\\Users\\Public") .. "\\Documents\\Anno 1800\\mcp-bridge\\"
local HEARTBEAT_TICKS = 10
local POLL_TICKS = 2
local MAX_DEPTH = 8

g_McpBridge = g_McpBridge or { lastId = nil, starts = 0 }
local B = g_McpBridge

-- Läuft schon ein Thread (Heartbeat jünger als 5 s)? Dann nichts tun.
if B.lastBeat ~= nil and (os.time() - B.lastBeat) < 5 then
  return
end

---------------------------------------------------------------------------
-- JSON
---------------------------------------------------------------------------
local function jsonString(s)
  s = s:gsub('[%c"\\]', function(c)
    local map = { ['"'] = '\\"', ['\\'] = '\\\\', ['\n'] = '\\n', ['\r'] = '\\r', ['\t'] = '\\t' }
    return map[c] or string.format("\\u%04x", c:byte())
  end)
  return '"' .. s .. '"'
end

local function isArray(t)
  local n = 0
  for k in pairs(t) do
    if math.type(k) ~= "integer" or k < 1 then return false end
    n = n + 1
  end
  for i = 1, n do if t[i] == nil then return false end end
  return true, n
end

local encode
encode = function(v, depth, seen)
  local tv = type(v)
  if v == nil then return "null"
  elseif tv == "boolean" then return v and "true" or "false"
  elseif tv == "number" then
    if v ~= v or v == math.huge or v == -math.huge then return "null" end
    if math.type(v) == "integer" then return tostring(v) end
    return string.format("%.10g", v)
  elseif tv == "string" then return jsonString(v)
  elseif tv == "table" then
    if seen[v] then return jsonString("<cycle>") end
    if depth >= MAX_DEPTH then return jsonString("<max depth>") end
    seen[v] = true
    local parts = {}
    local arr, n = isArray(v)
    if arr and n > 0 then
      for i = 1, n do parts[i] = encode(v[i], depth + 1, seen) end
      seen[v] = nil
      return "[" .. table.concat(parts, ",") .. "]"
    end
    for k, val in pairs(v) do
      parts[#parts + 1] = jsonString(tostring(k)) .. ":" .. encode(val, depth + 1, seen)
    end
    seen[v] = nil
    return "{" .. table.concat(parts, ",") .. "}"
  else
    -- userdata, function, thread
    return jsonString("<" .. tv .. ": " .. tostring(v) .. ">")
  end
end

local function toJson(v) return encode(v, 0, {}) end

---------------------------------------------------------------------------
-- Dateien
---------------------------------------------------------------------------
local function writeFile(name, content)
  local target = DIR .. name
  if os.rename then
    local tmp = target .. ".tmp"
    local f = io.open(tmp, "w")
    if not f then return false end
    f:write(content)
    f:close()
    if os.remove then os.remove(target) end
    if os.rename(tmp, target) then return true end
  end
  local f = io.open(target, "w")
  if not f then return false end
  f:write(content)
  f:close()
  return true
end

local function readFile(name)
  local f = io.open(DIR .. name, "r")
  if not f then return nil end
  local s = f:read("a")
  f:close()
  return s
end

---------------------------------------------------------------------------
-- Anfragen (je Anfrage eine Coroutine; darf mit coroutine.yield() Ticks abwarten)
---------------------------------------------------------------------------
local function finishRequest(r, ok, resp)
  B.req = nil
  if not ok then resp = { id = tonumber(r.id), ok = false, error = tostring(resp) } end
  if type(resp) ~= "table" then resp = { id = tonumber(r.id), ok = false, error = "keine Antwort" } end
  resp.ms = math.floor((os.clock() - r.t0) * 1000 + 0.5)
  local okJson, json = pcall(toJson, resp)
  if not okJson then
    json = toJson({ id = tonumber(r.id), ok = false, error = "encode: " .. tostring(json) })
  end
  writeFile("response.json", json)
end

local function resumeRequest()
  local r = B.req
  local ok, resp = coroutine.resume(r.co)
  if coroutine.status(r.co) == "dead" then finishRequest(r, ok, resp) end
end

local function checkRequest()
  local src = readFile("request.lua")
  if not src then return end
  local id = src:match("^%-%-id=(%d+)")
  if not id or id == B.lastId then return end
  B.lastId = id
  B.req = {
    id = id,
    t0 = os.clock(),
    co = coroutine.create(function()
      local fn, err = load(src, "=mcp", "t")
      if not fn then return { id = tonumber(id), ok = false, error = "compile: " .. tostring(err) } end
      local packed = table.pack(pcall(fn))
      if not packed[1] then return { id = tonumber(id), ok = false, error = tostring(packed[2]) } end
      local result
      if packed.n == 2 then result = packed[2]
      elseif packed.n > 2 then result = { table.unpack(packed, 2, packed.n) }
      end
      return { id = tonumber(id), ok = true, result = result }
    end),
  }
  resumeRequest()
end

local function heartbeat()
  B.lastBeat = os.time()
  writeFile("heartbeat.json", toJson({
    version = VERSION,
    time = B.lastBeat,
    clock = os.clock(),
    tick = B.tick,
    starts = B.starts,
    mode = B.mode or "thread",
    lastId = B.lastId,
    lastError = B.lastError,
  }))
end

-- Eigene Aufgaben (Jobs der App-Bibliothek im Notbetrieb, wenn system.start nichts mehr tickt)
B.addTask = function(co)
  B.tasks = B.tasks or {}
  B.tasks[#B.tasks + 1] = co
end

local function runTasks()
  if not B.tasks then return end
  for i = #B.tasks, 1, -1 do
    local co = B.tasks[i]
    if coroutine.status(co) == "dead" then table.remove(B.tasks, i)
    else coroutine.resume(co) end
  end
end

-- Ein Takt: Anfrage fortsetzen oder neue holen, Aufgaben fortsetzen, ab und zu Heartbeat.
local function step()
  B.tick = (B.tick or 0) + 1
  local ok, err = pcall(function()
    if B.req then resumeRequest()
    elseif B.tick % POLL_TICKS == 0 then checkRequest() end
    runTasks()
    if B.tick % HEARTBEAT_TICKS == 0 then heartbeat() end
  end)
  if not ok then B.lastError = tostring(err) end
end
B.step = step
B.heartbeat = heartbeat
B.version = VERSION

---------------------------------------------------------------------------
-- Thread (Normalbetrieb)
---------------------------------------------------------------------------
B.starts = (B.starts or 0) + 1
B.tick = 0
-- Erster Start in diesem Spielprozess: eine schon liegende request.lua stammt aus einer früheren Sitzung (die App
-- hat längst aufgegeben). Nicht ausführen, nur als erledigt merken – 06.12.: eine alte Anfrage mit einem Absturz-Aufruf
-- wurde bei jedem Spielstart wiederholt und hat die Lua-Engine jedes Mal abgeschossen.
if B.lastId == nil then
  local old = readFile("request.lua")
  B.lastId = old and old:match("^%-%-id=(%d+)") or "none"
end
B.lastError = nil
B.threadTime = os.time()   -- 3 s Vorlauf, bevor tick.lua den Notbetrieb annimmt
heartbeat()

system.start(function()
  while true do
    B.threadTime = os.time()
    B.mode = "thread"
    step()
    coroutine.yield()
  end
end, "mcp_lua_bridge")
