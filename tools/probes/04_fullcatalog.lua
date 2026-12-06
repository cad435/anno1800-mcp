-- ## Voller API-Katalog (Metatabellen aller Klassentabellen) in Datei
local classes = {}
for k, v in pairs(_G) do
  if type(k) == "string" and type(v) == "table" and k:match("^C.*%*$") then classes[#classes + 1] = k end
end
table.sort(classes)
local f = io.open(os.getenv("USERPROFILE") .. "\\Documents\\Anno 1800\\mcp-bridge\\api_catalog.txt", "w")
local n = 0
for _, name in ipairs(classes) do
  local mt = getmetatable(_G[name])
  f:write(name, "\n")
  if mt then
    local m = {}
    for mk, mv in pairs(mt) do
      if not tostring(mk):match("^__") and mk ~= "classtable" then
        m[#m + 1] = tostring(mk) .. (type(mv) == "string" and (" : " .. mv) or "()")
      end
    end
    table.sort(m)
    for _, line in ipairs(m) do f:write("    ", line, "\n") end
    n = n + #m
  end
end
f:close()
return { classes = #classes, members = n }
-- ## Aktuelle Insel: Basisdaten
local a = ts.Area.Current
return { id = a.ID, name = a.CityName, owner = a.Owner, ownerName = a.OwnerName, income = a.TotalIncome, debt = a.TotalDebt, valid = ts.Area.IsCurrentAreaValidIsland }
-- ## Aktuelle Insel: Bevölkerung
local p = ts.AreaPopulation
return { pop = p.PopulationCount, highest = p.HighestPopulationLevel and p.HighestPopulationLevel.GUID, globalPop = ts.Economy.PopulationCount, maxPop = ts.Economy.GetMaxReachedPopulationCount and ts.Economy.MaxReachedPopulationCount }
-- ## Aktuelle Insel: Lager einiger Waren (Fisch, Schnaps, Arbeitskleidung, Bretter, Ziegel)
local e = ts.Area.Current.Economy
local r = {}
for _, g in ipairs({ 1010200, 1010216, 1010237, 1010196, 1010205 }) do
  r[tostring(g)] = { name = ts.GetAssetData(g).Text, amount = e.GetStorageAmount(g), cap = e.GetStorageCapacity(g), delta = e.GetDelta(g), trend = e.GetStorageTrend(g) }
end
return r
