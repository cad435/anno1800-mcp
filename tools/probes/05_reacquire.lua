-- ## Insel-Eigenschaften, jedes Mal neu geholt
local function A() return ts.Area.Current end
return { name = A().CityName, owner = A().Owner, ownerName = A().OwnerName, income = A().TotalIncome, debt = A().TotalDebt, kontor = A().KontorID }
-- ## Lager, jedes Mal neu geholt
local function E() return ts.Area.Current.Economy end
local r = {}
for _, g in ipairs({ 1010200, 1010216, 1010237, 1010196, 1010205, 1010213 }) do
  r[#r + 1] = { g = g, name = ts.GetAssetData(g).Text, amount = E().GetStorageAmount(g), cap = E().GetStorageCapacity(g), delta = E().GetDelta(g), prod = E().GetRegisteredDeltaProduction(g), cons = E().GetRegisteredDeltaConsumption(g) }
end
return r
-- ## Lager über GetArea(ID) statt Current
local id = ts.Area.Current.ID
return { id = id, fishCurrent = ts.Area.Current.Economy.GetStorageAmount(1010200), fishById = ts.Area.GetAreaFromID(id).Economy.GetStorageAmount(1010200) }
