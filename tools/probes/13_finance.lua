-- ## Geld-Bilanz (ts.Money)
local r = {}
for _, k in ipairs({ "TotalIncome", "PopulationIncome", "MaintenanceIncome", "TradeIncome", "TradeShipIncome", "WarShipIncome", "CharterShipIncome", "NewspaperIncome", "RoyalTaxesIncome", "ShareIncome", "ShareLoosings", "SkyscraperMaintenanceIncome", "VisitorIncome" }) do
  local ok, v = pcall(function() return ts.Money[k] end)
  if not ok or v == nil then ok, v = pcall(function() return ts.Money["Get" .. k]() end) end
  r[k] = ok and v or ("ERR " .. tostring(v))
end
return r
-- ## Einfluss (ts.MetaInfluence)
local r = {}
for _, k in ipairs({ "BaseInfluence", "ResidenceInfluence", "CultureInfluence", "EngineerInfluence", "HaciendaInfluence", "MonumentEventInfluence", "ProfileLevelInfluence", "CharterInfluencePayback", "FreeTotalInfluence", "FreeRemainingInfluence", "SpentInfluence", "UsedPoints", "FreePoints", "InfluenceGainOnNextLevel" }) do
  local ok, v = pcall(function() return ts.MetaInfluence["Get" .. k]() end)
  if not ok or v == nil then ok, v = pcall(function() return ts.MetaInfluence[k] end) end
  r[k] = ok and v or ("ERR " .. tostring(v))
end
local spent = {}
for cat = 0, 12 do
  local ok, v = pcall(function() return ts.MetaInfluence.GetSpentInfluencePerCategory(cat) end)
  if ok and v and v ~= 0 then spent[tostring(cat)] = v end
end
r.spentPerCategory = spent
return r
-- ## Konten und Forschung
local M = function() return ts.Economy.MetaStorage end
local r = {}
for k, f in pairs({
  coins = function() return M().GetStorageAmount(1010017) end,
  influenceStock = function() return M().GetStorageAmount(1010190) end,
  research = function() return M().GetStorageAmount(119392) end,
  researchCap = function() return M().GetStorageCapacity(119392) end,
  researchPerMinute = function() return M().ResearchPerMinute end,
  nextCapIncrease = function() return M().NextResearchCapIncrease end,
  nextCapReq = function() return M().NextResearchCapIncreaseRequirement end,
  population = function() return ts.Economy.PopulationCount end,
  areaIncomeCurrent = function() return ts.Area.Current.TotalIncome end,
}) do
  local ok, v = pcall(f) r[k] = ok and v or ("ERR " .. tostring(v))
end
return r
