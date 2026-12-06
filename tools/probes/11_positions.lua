-- ## session-Objekt eines Gebäudes: Metatabelle und __type
local aid = 8642
local oid
for obj = 1, 200 do
  local o = (aid << 32) | obj
  local ok, g = pcall(function() return ts.GetGameObject(o).GUID end)
  if ok and g and g ~= 0 and pcall(function() return ts.GetGameObject(o).IsProduction end) and ts.GetGameObject(o).IsProduction then oid = o break end
end
if not oid then return "kein Objekt" end
local candidates = {
  byID = function() return session.getObjectByID(oid) end,
  getObject = function() return session.getObject(oid) end,
}
local r = { oid = oid, guid = ts.GetGameObject(oid).GUID }
for k, f in pairs(candidates) do
  local ok, o = pcall(f)
  if ok and o ~= nil then
    local mt = getmetatable(o)
    local keys = {}
    if mt then for mk, mv in pairs(mt) do keys[#keys + 1] = tostring(mk) .. ":" .. type(mv) end end
    local tkeys = {}
    if mt and type(mt.__type) == "table" then for tk, tv in pairs(mt.__type) do tkeys[#tkeys + 1] = tostring(tk) .. ":" .. type(tv) end end
    table.sort(keys) table.sort(tkeys)
    r[k] = { type = type(o), str = tostring(o), mt = keys, typeTable = tkeys }
  else
    r[k] = "ERR/nil " .. tostring(o)
  end
end
return r
