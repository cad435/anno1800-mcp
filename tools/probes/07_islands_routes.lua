-- ## Eigene Inseln aufzählen (AreaIndex 1, Session 0..15, Insel 0..127)
local t0 = os.clock()
local r = {}
for s = 0, 15 do
  for i = 0, 127 do
    local id = (1 << 13) + (i << 6) + s
    local ok, mine = pcall(function() return ts.Area.GetAreaFromID(id).IsOwnedByCurrentParticipant end)
    if ok and mine then
      r[#r + 1] = { id = id, session = s, island = i, name = ts.Area.GetAreaFromID(id).CityName, pop = ts.Area.GetAreaFromID(id).Economy.PopulationCount }
    end
  end
end
return { ms = math.floor((os.clock() - t0) * 1000), count = #r, islands = r }
-- ## Route 6 und 99 im Detail (Stationen 0..5)
local function info(n)
  local R = function() return ts.TradeRoute.GetRoute(n) end
  local st = {}
  for j = 0, 5 do
    local ok, v = pcall(function() return R().GetStation(j).StationBelongsToCurrentParticipant end)
    st[#st + 1] = ok and tostring(v) or "ERR"
  end
  return { errors = R().ActiveErrorCount, noShips = R().NoShipsActive, noGoods = R().NoGoodsActive, notEnoughStations = R().NotEnoughStationsActive, stations = st }
end
return { r6 = info(6), r21 = info(21), r99 = info(99), r5000 = info(5000) }
