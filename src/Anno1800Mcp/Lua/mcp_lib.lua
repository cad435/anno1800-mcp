-- Anno1800Mcp Lua-Bibliothek. Wird von der App per lua_eval geladen (g_McpLib), läuft im Bridge-Thread.
-- Lange Scans geben mit coroutine.yield() die Kontrolle an das Spiel zurück (ein Tick ~100 ms),
-- damit das Spiel nicht ruckelt. Regel: TextSource-Objekte vor jedem Lesen neu holen (G(), A()).

local L = { version = "__VERSION__" }
local DIR = (os.getenv("USERPROFILE") or "C:\\Users\\Public") .. "\\Documents\\Anno 1800\\mcp-bridge\\"

-- Kooperatives Abgeben: nach OPS_PER_TICK Leseoperationen einen Tick warten, ab und zu Lebenszeichen geben.
-- Läuft ein Job (eigener Thread, L.start), bekommt der Job das Lebenszeichen; die Bridge schreibt ihren Heartbeat selbst.
local OPS_PER_TICK = 1500
local ops, yields = 0, 0
local current = nil  -- laufender Job (nur einer gleichzeitig)
local function beat()
  if current then current.beat = os.time() return end
  if g_McpBridge and g_McpBridge.heartbeat then g_McpBridge.heartbeat() return end   -- Bridge >= 0.3.0
  if g_McpBridge then g_McpBridge.lastBeat = os.time() end
  local f = io.open(DIR .. "heartbeat.json", "w")
  if f then
    f:write(string.format('{"version":"0.2.0","lib":"%s","time":%d,"tick":%d,"busy":true}', L.version, os.time(), g_McpBridge and g_McpBridge.tick or 0))
    f:close()
  end
end
local function step(n)
  ops = ops + (n or 1)
  if ops >= OPS_PER_TICK then
    ops = 0
    yields = yields + 1
    if current or yields % 20 == 0 then beat() end
    coroutine.yield()
  end
end
L.step = step

-- Jobs: lange Scans in einem eigenen Lua-Thread. Wirft das Spiel beim Lesen eine C++-Ausnahme, beendet die Engine
-- nur diesen Thread (Log: "LuaExceptionHandler ... protected_function call") – die Bridge läuft weiter.
-- Der Job merkt sich das zuletzt gelesene Objekt (lastOid), damit man den Auslöser findet.
L.jobs = L.jobs or {}
local jobSeq = 0
function L.start(f)
  if current and current.state == "running" and os.time() - (current.beat or current.started) < 10 then
    return { error = "busy", job = current.id }
  end
  jobSeq = jobSeq + 1
  local job = { id = jobSeq, state = "running", started = os.time(), beat = os.time() }
  L.jobs[job.id] = job
  current = job
  local runner = function()
    local ok, res = pcall(f)
    if ok then job.result = res job.state = "done" else job.error = tostring(res) job.state = "error" end
    if current == job then current = nil end
  end
  local B = g_McpBridge
  if B and B.mode == "trigger" and B.addTask then
    B.addTask(coroutine.create(runner))   -- Notbetrieb: Lua-Threads tot, Bridge setzt den Job selbst fort
  else
    system.start(runner, "mcp_job_" .. job.id)
  end
  return { job = job.id }
end
function L.job(id)
  local j = L.jobs[id]
  if not j then return { state = "unknown", now = os.time() } end
  local out = { state = j.state, now = os.time(), beat = j.beat, lastOid = j.lastOid, lastGuid = j.lastGuid, count = j.count }
  if j.state ~= "running" then
    out.result, out.error = j.result, j.error
    L.jobs[id] = nil
  end
  return out
end
-- Abgebrochenen Job (Thread von der Engine beendet) freigeben, damit ein neuer starten kann.
function L.dropJob(id)
  local j = L.jobs[id]
  if j and current == j then current = nil end
  L.jobs[id] = nil
  return true
end
local function track(oid, guid)
  if current then
    current.lastOid = oid
    current.lastGuid = guid
    current.count = (current.count or 0) + 1
  end
end

local function try(f, ...)
  local ok, v = pcall(f, ...)
  if ok then return v end
  return nil
end

-- AreaID <-> Tabelle (Serpens66 LuaTools)
function L.areaId(session, island, areaIndex)
  return ((areaIndex or 1) << 13) + (island << 6) + session
end
function L.splitAreaId(aid)
  return { areaIndex = (aid & 0xE000) >> 13, island = (aid & 0x1FC0) >> 6, session = aid & 0xF }
end
function L.oid(aid, obj) return (aid << 32) | obj end

function L.pid() return ts.Participants.GetCurrentParticipantID end

-- Bauen (nur aktive Session, als Job): plan = { {guid=, street=true|false, wait=Ticks, scripts={"C:/…/x.py", …}}, … }
-- Die Python-Skripte erzeugt die App (Core/BuildService); sie spielen Bau-Ereignisse über den Replay-Player ab und
-- brauchen dafür das Gebäude bzw. den Straßentyp am Cursor. game.startBuild(guid) SCHALTET UM (bei aktivem Modus aus).
local function ticks(n) for _ = 1, n do beat() coroutine.yield() end end
local function ghost() return try(function() return ts.BuildMode.BuildMode.Object.GUID end) or 0 end
local function streetMode() return try(function() return ts.BuildMode.IsStreetMode end) == true end
local function inMode(g) if g.street then return streetMode() end return ghost() == g.guid end
function L.build(plan)
  local out = {}
  for i, g in ipairs(plan) do
    local cur = ghost()
    if cur ~= 0 and cur ~= g.guid then game.startBuild(cur) ticks(2) end   -- anderes Gebäude am Cursor: erst beenden
    for _ = 1, 3 do
      if inMode(g) then break end
      game.startBuild(g.guid)
      ticks(3)
    end
    if inMode(g) then
      for _, s in ipairs(g.scripts) do
        console.startScript(s)
        ticks(g.wait or 3)
      end
      out[#out + 1] = { group = i, ok = true }
      if inMode(g) then game.startBuild(g.guid) ticks(2) end                -- Bau-Modus wieder verlassen
    else
      out[#out + 1] = { group = i, error = "Bau-Modus für " .. g.guid .. " ließ sich nicht starten" }
    end
  end
  return out
end

-- Session der aktiven (angezeigten) Region, -1 wenn unbekannt.
function L.activeSession()
  local cur = try(function() return ts.Area.Current.ID end)
  return cur and cur.SessionID or -1
end
-- Wohnhäuser/Fabriken nur in der AKTIVEN Session lesen: Lesen von Gebäuden einer anderen Session hat zweimal eine
-- C++-Ausnahme im Spiel ausgelöst (Log "LuaExceptionHandler … protected_function call"), danach liefen keine
-- Lua-Threads mehr bis zum Spielneustart (2026-12-01, aus Enbesa heraus Gebäude der Alten Welt gelesen).
local function isActive(aid) return (aid & 0x3F) == L.activeSession() end

-- Eigene Inseln: Kontor (IsKontor, Owner == pid) unter den ersten Objekt-IDs jeder Area suchen.
function L.ownAreas()
  local pid = L.pid()
  local out = {}
  local cur = try(function() return ts.Area.Current.ID end)
  local curSession = cur and cur.SessionID or -1
  for s = 0, 15 do
    for i = 0, 127 do
      local aid = L.areaId(s, i, 1)
      for obj = 1, 4 do
        local oid = L.oid(aid, obj)
        step()
        local guid = try(function() return ts.GetGameObject(oid).GUID end)
        if guid and guid ~= 0 then
          step(2)
          if try(function() return ts.GetGameObject(oid).IsKontor end)
             and try(function() return ts.GetGameObject(oid).Owner end) == pid then
            local name = nil
            if s == curSession then name = try(function() return ts.Area.GetAreaFromID(aid).CityName end) end
            out[#out + 1] = {
              aid = aid, session = s, island = i, kontorOid = oid,
              sessionGuid = try(function() return ts.GetGameObject(oid).SessionGuid end),
              name = (name ~= "" and name) or nil,
              active = (s == curSession),
            }
            break
          end
        end
      end
    end
  end
  return out
end

-- Ein Objekt lesen und in die Wohnhaus-/Fabrik-Summen eintragen. true, wenn das Objekt existiert.
local function scanOne(oid, res, fac)
  local G = function() return ts.GetGameObject(oid) end
  step()
  track(oid, nil)
  local guid = try(function() return G().GUID end)
  if not guid or guid == 0 then return false end
  track(oid, guid)
  step(2)
  if try(function() return G().IsResidence end) then
    step(6)
    local lvl = try(function() return G().Residence.PopulationLevel.Guid end) or 0
    local r = res[lvl]
    if not r then r = { houses = 0, residents = 0, max = 0, happinessSum = 0, movingOut = 0, movingIn = 0, money = 0, research = 0, influence = 0 } res[lvl] = r end
    r.houses = r.houses + 1
    step(3)
    r.money = r.money + (try(function() return G().Residence.MoneyOutput end) or 0)
    r.research = r.research + (try(function() return G().Residence.ResearchOutput end) or 0)
    r.influence = r.influence + (try(function() return G().Residence.Influence end) or 0)
    r.residents = r.residents + (try(function() return G().Residence.ResidentCount end) or 0)
    r.max = r.max + (try(function() return G().Residence.ResidentMax end) or 0)
    r.happinessSum = r.happinessSum + (try(function() return G().Residence.Happiness end) or 0)
    if try(function() return G().Residence.PopulationMovesOut end) then r.movingOut = r.movingOut + 1 end
    if try(function() return G().Residence.PopulationMovesIn end) then r.movingIn = r.movingIn + 1 end
  elseif try(function() return G().IsProduction end) then
    step(6)
    local f = fac[guid]
    if not f then f = { count = 0, prodSum = 0, fullOutput = 0, noWarehouse = 0, noFertility = 0, paused = 0 } fac[guid] = f end
    f.count = f.count + 1
    f.prodSum = f.prodSum + (try(function() return G().Factory.Productivity end) or 0)
    if try(function() return G().Factory.FullOutputStorage end) then f.fullOutput = f.fullOutput + 1 end
    if try(function() return G().Factory.NoWarehouseInRange end) then f.noWarehouse = f.noWarehouse + 1 end
    if try(function() return G().Factory.NeedsAFertility end) and not try(function() return G().Factory.HasNeededFertility end) then
      f.noFertility = f.noFertility + 1
    end
    if try(function() return G().Pausable.IsPaused end) then f.paused = f.paused + 1 end
  end
  return true
end

local function scanResult(aid, objects, res, fac)
  -- In Listen umwandeln (JSON-Arrays)
  local resList, facList = {}, {}
  for lvl, r in pairs(res) do r.level = lvl resList[#resList + 1] = r end
  for g, f in pairs(fac) do f.guid = g facList[#facList + 1] = f end
  return { aid = aid, objects = objects, residences = resList, factories = facList }
end

-- Alle Objekte einer Area durchgehen; endet nach maxMiss aufeinanderfolgenden leeren Objekt-IDs.
-- (Rückfallweg ohne Hook-DLL. Mit DLL: scanObjects mit den bekannten Objekt-IDs.)
function L.scanArea(aid, maxMiss)
  if not isActive(aid) then return { aid = aid, skipped = "inactive" } end
  maxMiss = maxMiss or 1500
  local res, fac = {}, {}
  local objects, miss, obj = 0, 0, 0
  while miss < maxMiss do
    obj = obj + 1
    if scanOne(L.oid(aid, obj), res, fac) then
      miss = 0
      objects = objects + 1
    else
      miss = miss + 1
    end
  end
  local r = scanResult(aid, objects, res, fac)
  r.lastObjectId = obj - miss
  return r
end

-- Nur die angegebenen Objekt-IDs einer Area lesen (Liste aus dem Speicher-Abzug der Hook-DLL).
function L.scanObjects(aid, objs)
  if not isActive(aid) then return { aid = aid, skipped = "inactive" } end
  local res, fac, objects = {}, {}, 0
  for _, obj in ipairs(objs) do
    if scanOne(L.oid(aid, obj), res, fac) then objects = objects + 1 end
  end
  return scanResult(aid, objects, res, fac)
end

-- Mehrere Areas mit bekannten Objekt-IDs scannen. list = { {aid=, objs={...}, <weitere Felder>}, ... };
-- weitere Felder (session, island, name, sessionGuid, active) werden ins Ergebnis übernommen.
function L.scanAreas(list)
  local out = {}
  for _, a in ipairs(list) do
    local r = L.scanObjects(a.aid, a.objs)
    for k, v in pairs(a) do if k ~= "objs" and r[k] == nil then r[k] = v end end
    out[#out + 1] = r
  end
  return out
end

-- Besitzer und (in der aktiven Session) Name je Area. list = { {aid=, objs={<Objekt-IDs von Gebäuden>}}, ... }
-- Ein Besitzer zählt nur, wenn Lua das Objekt auch findet (GUID ~= 0); sonst bleibt er unbekannt (nil).
-- (Nicht gefundene Objekte melden Owner 0 – das ist zugleich die ID von Human0 und täuschte "eigene Insel" vor.)
function L.areaOwners(list)
  local pid = L.pid()
  local cur = try(function() return ts.Area.Current.ID end)
  local curSession = cur and cur.SessionID or -1
  local out = {}
  for _, a in ipairs(list) do
    local owner, sample = nil, nil
    for _, obj in ipairs(a.objs or { a.obj }) do
      step(3)
      local oid = L.oid(a.aid, obj)
      track(oid, nil)
      local guid = try(function() return ts.GetGameObject(oid).GUID end)
      if guid and guid ~= 0 then
        owner = try(function() return ts.GetGameObject(oid).Owner end)
        sample = guid
        break
      end
    end
    local session = a.aid & 0x3F
    local name = nil
    if session == curSession then name = try(function() return ts.Area.GetAreaFromID(a.aid).CityName end) end
    out[#out + 1] = { aid = a.aid, owner = owner, sample = sample, own = (owner ~= nil and owner == pid),
                      active = (session == curSession), name = (name ~= "" and name) or nil }
  end
  return out
end

-- Mehrere Areas scannen (für islands_overview / population_overview), Rückfallweg ohne Hook-DLL.
function L.scanOwn()
  local areas = L.ownAreas()
  for _, a in ipairs(areas) do
    local s = L.scanArea(a.aid)
    a.objects, a.residences, a.factories, a.skipped = s.objects, s.residences, s.factories, s.skipped
  end
  return areas
end

-- Blaupausen (gesetzt, aber mangels Baumaterial noch nicht gebaut) unter den Objekt-IDs einer Area.
-- Eigenschaft heißt im Spiel wirklich "IsBlueprunt". Nur aktive Session (Gebäude anderer Sessions lesen ist riskant).
function L.blueprints(aid, objs)
  if not isActive(aid) then return { skipped = "inactive" } end
  local out = {}
  for _, obj in ipairs(objs) do
    step(1)
    local oid = L.oid(aid, obj)
    if try(function() return ts.GetGameObject(oid).IsBlueprunt end) == true then out[#out + 1] = obj end
  end
  return { ids = out, n = #out }
end

-- Betriebe und Wohnhäuser einzeln (nur aktive Session): je Betrieb GUID, Produktivität, Zykluszeit (ms, live, mit Items/
-- Buffs), Status; je Wohnhaus Stufe und Bewohner. Blaupausen zählen nicht. objs = Objekt-IDs (aus dem Speicher-Abzug).
function L.rates(aid, objs)
  if not isActive(aid) then return { skipped = "inactive" } end
  local fac, res = {}, {}
  for _, obj in ipairs(objs) do
    step(2)
    local oid = L.oid(aid, obj)
    local G = function() return ts.GetGameObject(oid) end
    local guid = try(function() return G().GUID end)
    if guid and guid ~= 0 and not try(function() return G().IsBlueprunt end) then
      if try(function() return G().IsProduction end) then
        step(6)
        fac[#fac + 1] = {
          obj = obj, guid = guid,
          prod = try(function() return G().Factory.Productivity end) or 0,
          base = try(function() return G().Factory.ProductivityBase end) or 1,
          upg = try(function() return G().Factory.ProductivityUpgrade end) or 0,
          cycle = try(function() return G().Factory.CycleTime end) or 0,
          paused = try(function() return G().Pausable.IsPaused end) == true,
          full = try(function() return G().Factory.FullOutputStorage end) == true,
          noWh = try(function() return G().Factory.NoWarehouseInRange end) == true,
        }
      elseif try(function() return G().IsResidence end) then
        step(3)
        res[#res + 1] = { obj = obj, level = try(function() return G().Residence.PopulationLevel.Guid end) or 0,
                          residents = try(function() return G().Residence.ResidentCount end) or 0 }
      end
    end
  end
  return { factories = fac, residences = res }
end

-- Versorgung je Stufe und Bedarf (nur aktive Session). needs = { [Stufen-GUID] = { Waren-GUIDs } }.
-- Je Wohnhaus Residence.GetCurrentSupplyForGood / GetMaxSupplyForGood (Versorgungs-Gewichte, wie im Hausmenü).
function L.supply(aid, objs, needs)
  if not isActive(aid) then return { skipped = "inactive" } end
  local agg = {}
  for _, obj in ipairs(objs) do
    step(2)
    local oid = L.oid(aid, obj)
    local G = function() return ts.GetGameObject(oid) end
    if try(function() return G().IsResidence end) and not try(function() return G().IsBlueprunt end) then
      local lvl = try(function() return G().Residence.PopulationLevel.Guid end) or 0
      local list = needs[lvl]
      if list then
        local a = agg[lvl]
        if not a then a = { level = lvl, houses = 0, residents = 0, goods = {} } agg[lvl] = a end
        a.houses = a.houses + 1
        a.residents = a.residents + (try(function() return G().Residence.ResidentCount end) or 0)
        for _, p in ipairs(list) do
          step(2)
          local cur = try(function() return G().Residence.GetCurrentSupplyForGood(p) end) or 0
          local max = try(function() return G().Residence.GetMaxSupplyForGood(p) end) or 0
          local g = a.goods[p]
          if not g then g = { p = p, cur = 0, max = 0, short = 0 } a.goods[p] = g end
          g.cur = g.cur + cur
          g.max = g.max + max
          if max > 0 and cur < max then g.short = g.short + 1 end
        end
      end
    end
  end
  local out = {}
  for _, a in pairs(agg) do
    local gl = {}
    for _, g in pairs(a.goods) do gl[#gl + 1] = g end
    a.goods = gl
    out[#out + 1] = a
  end
  return { tiers = out }
end

-- Ruinen wie der Ruinen-Knopf des Spiels: nächste Ruine auswählen, Objekt-ID merken, bis sie sich wiederholt.
-- Ändert die Auswahl (Kamera springt evtl. mit). Nur aktive Session.
function L.ruins(maxCount)
  local found, seen = {}, {}
  for _ = 1, (maxCount or 200) do
    ts.Selection.SetSelectNextRuin()
    ticks(2)
    local name = try(function() return session.getSelectedFactory():getName() end)
    local oid = name and tonumber(string.match(name, "oid (%d+)"))
    if not oid or seen[oid] then break end
    seen[oid] = true
    found[#found + 1] = { oid = oid, guid = try(function() return ts.GetGameObject(oid).GUID end) }
  end
  return { ruins = found }
end

-- Lager einer Insel (nur aktive Session). products = Liste von GUIDs.
function L.storage(aid, products)
  local E = function() return ts.Area.GetAreaFromID(aid).Economy end
  if not try(function() return ts.Area.GetAreaFromID(aid).IsOwnedByCurrentParticipant end) then
    return { error = "Insel nicht in der aktiven Session oder nicht deine Insel" }
  end
  local out = {}
  for _, g in ipairs(products) do
    step(3)
    local amount = try(function() return E().GetStorageAmount(g) end) or 0
    local cap = try(function() return E().GetStorageCapacity(g) end) or 0
    if amount > 0 or cap > 0 then
      out[#out + 1] = { guid = g, amount = amount, capacity = cap, trend = try(function() return E().GetStorageTrend(g) end) }
    end
  end
  return {
    aid = aid,
    name = try(function() return ts.Area.GetAreaFromID(aid).CityName end),
    population = try(function() return E().PopulationCount end),
    income = try(function() return ts.Area.GetAreaFromID(aid).TotalIncome end),
    goods = out,
  }
end

-- Handelsrouten mit aktiven Fehlern (Routen-IDs 0..maxId)
local ROUTE_FLAGS = {
  "NoShipsActive", "NoGoodsActive", "NotEnoughStationsActive", "AllShipsPausedActive", "StorageEmptyActive",
  "StorageFullActive", "LongWaitingTimeActive", "GoodsDontMatchActive", "MismatchingGoodActive", "NoTradeRightsActive",
  "NoValidPierActive", "NotEnoughSlotsErrorActive", "NotEnoughSlotsForShipsErrorActive", "IslandUnderSiegeActive",
  "LoadedGoodNeverUnloadedActive", "UnloadedGoodNeverLoadedActive", "ConfiguredGoodNotTradedActive",
}
function L.routeProblems(maxId, ids)
  maxId = maxId or 200
  if not ids then ids = {} for id = 0, maxId do ids[#ids + 1] = id end end
  local out = {}
  for _, id in ipairs(ids) do
    local R = function() return ts.TradeRoute.GetRoute(id) end
    step()
    local n = try(function() return R().ActiveErrorCount end) or 0
    if n > 0 then
      local flags = {}
      for _, fl in ipairs(ROUTE_FLAGS) do
        step()
        if try(function() return R()["Get" .. fl]() end) or try(function() return R()[fl] end) then flags[#flags + 1] = fl end
      end
      out[#out + 1] = { id = id, errors = n, flags = flags, lostShip = try(function() return R().GetLostShipName() end) }
    end
  end
  return out
end

-- Geld, Einfluss, Forschung, Konten (global für den Spieler)
local MONEY_KEYS = { "TotalIncome", "PopulationIncome", "MaintenanceIncome", "TradeIncome", "TradeShipIncome", "WarShipIncome",
  "CharterShipIncome", "NewspaperIncome", "RoyalTaxesIncome", "ShareIncome", "ShareLoosings", "SkyscraperMaintenanceIncome", "VisitorIncome" }
local INFLUENCE_KEYS = { "BaseInfluence", "ResidenceInfluence", "CultureInfluence", "EngineerInfluence", "HaciendaInfluence",
  "MonumentEventInfluence", "ProfileLevelInfluence", "CharterInfluencePayback", "InfluenceGainOnNextLevel" }
function L.finance()
  local money, influence, spent = {}, {}, {}
  for _, k in ipairs(MONEY_KEYS) do
    local v = try(function() return ts.Money[k] end)
    if type(v) == "number" then money[k] = v end
  end
  for _, k in ipairs(INFLUENCE_KEYS) do
    local v = try(function() return ts.MetaInfluence["Get" .. k]() end)
    if type(v) == "number" then influence[k] = v end
  end
  for cat = 0, 15 do
    local v = try(function() return ts.MetaInfluence.GetSpentInfluencePerCategory(cat) end)
    if type(v) == "number" then spent[#spent + 1] = { category = cat, spent = v } end
  end
  local M = function() return ts.Economy.MetaStorage end
  return {
    money = money,
    influence = influence,
    influenceSpent = spent,
    accounts = {
      coins = try(function() return M().GetStorageAmount(1010017) end),
      influenceFree = try(function() return M().GetStorageAmount(1010190) end),
      influenceTotal = try(function() return M().GetStorageCapacity(1010190) end),
      research = try(function() return M().GetStorageAmount(119392) end),
      researchCap = try(function() return M().GetStorageCapacity(119392) end),
      researchPerMinute = try(function() return M().ResearchPerMinute end),
      nextResearchCapIncrease = try(function() return M().NextResearchCapIncrease end),
      nextResearchCapRequirement = try(function() return M().NextResearchCapIncreaseRequirement end),
      population = try(function() return ts.Economy.PopulationCount end),
    },
  }
end

g_McpLib = L
return L.version
