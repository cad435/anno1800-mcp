-- ## Aktuelle Session/Insel
local A = function() return ts.Area.Current end
return { session = session.getSessionGUID(), id = A().ID, name = A().CityName }
-- ## Aktuelle Session (SessionID aus Current): alle IslandID x AreaIndex mit Namen oder Besitzer
local cur = ts.Area.Current.ID
local s = cur.SessionID
local r, errs = {}, 0
for ai = 0, 7 do
  for i = 0, 127 do
    local id = (ai << 13) + (i << 6) + s
    local ok, name = pcall(function() return ts.Area.GetAreaFromID(id).CityName end)
    if not ok then errs = errs + 1
    elseif name ~= nil and name ~= "" then
      r[#r + 1] = { id = id, ai = ai, island = i, name = name, owner = ts.Area.GetAreaFromID(id).Owner, mine = ts.Area.GetAreaFromID(id).IsOwnedByCurrentParticipant, pop = ts.Area.GetAreaFromID(id).Economy.PopulationCount }
    end
  end
end
return { session = s, errors = errs, found = r }
-- ## Andere Sessions: irgendein Name?
local r = {}
for s = 0, 15 do
  local names = 0
  for i = 0, 127 do
    local ok, name = pcall(function() return ts.Area.GetAreaFromID((1 << 13) + (i << 6) + s).CityName end)
    if ok and name ~= nil and name ~= "" then names = names + 1 end
  end
  r[#r + 1] = s .. ":" .. names
end
return r
