-- ## Insel-ID als Zahl?
local okA, idA = pcall(function() return ts.Area.Current.GetID() end)
local okB, idB = pcall(function() return tostring(ts.Area.Current.ID) end)
local okC, idC = pcall(function() return ts.Area.Current.ID.AreaIndex end)
return { getID = okA and idA or tostring(idA), tostr = idB, field = okC and idC or tostring(idC) }
-- ## GetAreaFromID mit Kandidaten
local r = {}
for _, n in ipairs({ 1, 5, 8193, 20481, 327681, 65537 }) do
  local ok, name = pcall(function() return ts.Area.GetAreaFromID(n).CityName end)
  r[tostring(n)] = ok and name or ("ERR " .. tostring(name))
end
return r
-- ## Routen 0..40 abtasten
local r = {}
for i = 0, 40 do
  local ok, cnt = pcall(function() return ts.TradeRoute.GetRoute(i).ActiveErrorCount end)
  if ok then
    local okN, noShips = pcall(function() return ts.TradeRoute.GetRoute(i).NoShipsActive end)
    r[#r + 1] = { i = i, errors = cnt, noShips = okN and noShips or nil }
  elseif i < 2 then
    r[#r + 1] = { i = i, err = tostring(cnt) }
  end
end
return r
-- ## Produktionsstatistik: Argument-Varianten für Fisch
local P = function() return ts.EconomyStatistic.ProductionStatistic end
local r = {}
for name, fn in pairs({
  none = function() return P().GetProductGeneration() end,
  guid = function() return P().GetProductGeneration(1010200) end,
  guidDelta = function() return P().GetProductDelta(1010200) end,
}) do
  local ok, v = pcall(fn) r[name] = ok and v or ("ERR " .. tostring(v))
end
r.selectedAreas = ts.EconomyStatistic.NumOfSelectedAreas
return r
