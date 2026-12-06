-- ## Metatabelle von ts.Economy
local mt = getmetatable(ts.Economy) if not mt then return type(ts.Economy) end local t = {} for k, v in pairs(mt) do t[#t+1] = tostring(k) .. "=" .. (type(v) == "string" and v or type(v)) end table.sort(t) return t
-- ## Metatabelle von ts.AreaPopulation
local mt = getmetatable(ts.AreaPopulation) if not mt then return type(ts.AreaPopulation) end local t = {} for k, v in pairs(mt) do t[#t+1] = tostring(k) .. "=" .. (type(v) == "string" and v or type(v)) end table.sort(t) return t
-- ## Metatabelle von ts.Area (CAreaLoader)
local mt = getmetatable(ts.Area) if not mt then return type(ts.Area) end local t = {} for k, v in pairs(mt) do t[#t+1] = tostring(k) .. "=" .. (type(v) == "string" and v or type(v)) end table.sort(t) return t
-- ## Metatabelle von ts.Area.Current
local o = ts.Area.Current local mt = getmetatable(o) if not mt then return type(o) end local t = {} for k, v in pairs(mt) do t[#t+1] = tostring(k) .. "=" .. (type(v) == "string" and v or type(v)) end table.sort(t) return t
-- ## Metatabelle von ts.TradeRoute
local o = ts.GetTradeRoute() local mt = getmetatable(o) if not mt then return type(o) end local t = {} for k, v in pairs(mt) do t[#t+1] = tostring(k) .. "=" .. (type(v) == "string" and v or type(v)) end table.sort(t) return t
-- ## Klassentabelle CAreaEconomyTextSource* Metatabelle
local c = _G["CAreaEconomyTextSource*"] local mt = getmetatable(c) if not mt then return "no mt" end local t = {} for k, v in pairs(mt) do t[#t+1] = tostring(k) .. "=" .. type(v) end table.sort(t) return t
