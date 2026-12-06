-- ## pairs() über session-Objekt + getProperty-Varianten
local oid = 37117107372049
local o = session.getObjectByID(oid)
local fields = {}
local ok = pcall(function() for k, v in pairs(o) do fields[#fields + 1] = tostring(k) .. "=" .. type(v) .. ":" .. tostring(v):sub(1, 40) end end)
table.sort(fields)
local r = { pairsOk = ok, fields = fields, name = tostring(o:getName()), typ = tostring(o:getType()) }
local props = {}
for _, p in ipairs({ "Position", "position", "Transform", "Building", "Factory7", "Factory", "Object", "Mesh", "Blocking", "Walking", "Nameable" }) do
  local okp, v = pcall(function() return o:getProperty(p) end)
  props[p] = okp and (type(v) .. ":" .. tostring(v):sub(1, 60)) or ("ERR " .. tostring(v):sub(1, 80))
end
r.props = props
return r
-- ## Felder des Building-Properties (falls vorhanden)
local o = session.getObjectByID(37117107372049)
local okp, b = pcall(function() return o:getProperty("Building") end)
if not okp or b == nil then return "kein Building: " .. tostring(b) end
local mt = getmetatable(b) local t = {}
if mt then for k, v in pairs(mt) do t[#t + 1] = tostring(k) .. ":" .. type(v) end end
local f = {} pcall(function() for k, v in pairs(b) do f[#f + 1] = tostring(k) .. "=" .. tostring(v):sub(1, 40) end end)
table.sort(t) table.sort(f)
return { mt = t, fields = f }
