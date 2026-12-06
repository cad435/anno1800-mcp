-- ## Kontor von Crown Falls per GetGameObject (gleiche Session)
local oid = (8261 << 32) | 1
local G = function() return ts.GetGameObject(oid) end
local r = {}
for k, f in pairs({ guid = function() return G().GUID end, owner = function() return G().Owner end, areaName = function() return G().Area.CityName end, areaPop = function() return G().Area.Economy.PopulationCount end, fish = function() return G().Area.Economy.GetStorageAmount(1010200) end }) do
  local ok, v = pcall(f) r[k] = ok and v or ("ERR " .. tostring(v))
end
return r
-- ## Andere Sessions: Kontore (ObjectID 1..3) mit eigenem Besitzer suchen
local t0 = os.clock()
local found = {}
for s = 0, 15 do
  if s ~= 5 then
    for i = 0, 127 do
      local aid = (1 << 13) + (i << 6) + s
      for obj = 1, 2 do
        local oid = (aid << 32) | obj
        local ok, guid = pcall(function() return ts.GetGameObject(oid).GUID end)
        if ok and guid and guid ~= 0 then
          local okO, owner = pcall(function() return ts.GetGameObject(oid).Owner end)
          local okN, name = pcall(function() return ts.GetGameObject(oid).Area.CityName end)
          found[#found + 1] = { s = s, i = i, obj = obj, guid = guid, owner = okO and owner or "?", name = okN and name or "?" }
        end
      end
    end
  end
end
return { ms = math.floor((os.clock() - t0) * 1000), n = #found, first = { table.unpack(found, 1, math.min(#found, 25)) } }
-- ## Globale Kennzahlen
local r = {}
for k, f in pairs({ pop = function() return ts.Economy.PopulationCount end, maxPop = function() return ts.Economy.MaxReachedPopulationCount end, metaFish = function() return ts.Economy.MetaStorage.GetStorageAmount(1010200) end }) do
  local ok, v = pcall(f) r[k] = ok and v or ("ERR " .. tostring(v))
end
return r
