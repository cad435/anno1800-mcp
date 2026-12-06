-- ## Zwei Wohnhäuser der aktiven Insel: OID, GUID und Userdata-Adresse
local cur = ts.Area.Current.ID
local aid = (cur.AreaIndex << 13) + (cur.IslandID << 6) + cur.SessionID
local out = {}
for obj = 1, 6000 do
  local oid = (aid << 32) | obj
  local ok, isRes = pcall(function() return ts.GetGameObject(oid).IsResidence end)
  if ok and isRes then
    local u = session.getObjectByID(oid)
    out[#out + 1] = { oid = oid, obj = obj, guid = ts.GetGameObject(oid).GUID, ud = tostring(u):match("(%x+)$") }
    if #out >= 4 then break end
  end
end
return { aid = aid, houses = out }
