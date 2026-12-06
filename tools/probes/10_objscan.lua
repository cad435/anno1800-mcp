-- ## Objekte scannen: aktuelle Insel 8261 und fremde Session (s2 i6 = 8578), ObjectID 1..4000
local function scan(aid, maxObj)
  local t0 = os.clock()
  local n, prod, res, kontor, sample = 0, 0, 0, 0, nil
  for obj = 1, maxObj do
    local oid = (aid << 32) | obj
    local ok, guid = pcall(function() return ts.GetGameObject(oid).GUID end)
    if ok and guid and guid ~= 0 then
      n = n + 1
      local G = function() return ts.GetGameObject(oid) end
      if G().IsProduction then
        prod = prod + 1
        if not sample then
          local s = { oid = oid, guid = guid, name = ts.GetAssetData(guid).Text }
          for k, f in pairs({ productivity = function() return G().Factory.Productivity end, fullOut = function() return G().Factory.FullOutputStorage end, noWh = function() return G().Factory.NoWarehouseInRange end, session = function() return G().SessionGuid end }) do
            local ok2, v = pcall(f) s[k] = ok2 and v or ("ERR " .. tostring(v))
          end
          sample = s
        end
      elseif G().IsResidence then res = res + 1
      elseif G().IsKontor then kontor = kontor + 1 end
    end
  end
  return { aid = aid, objects = n, production = prod, residences = res, kontors = kontor, ms = math.floor((os.clock() - t0) * 1000), sample = sample }
end
return { here = scan(8261, 4000), other = scan(8578, 4000) }
