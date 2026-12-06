-- ## globals
local t = {} for k, v in pairs(_G) do t[#t+1] = k .. ":" .. type(v) end table.sort(t) return t
-- ## ts keys (pairs)
local t = {} for k, v in pairs(ts) do t[#t+1] = tostring(k) .. ":" .. type(v) end table.sort(t) return t
-- ## ts metatable
local mt = getmetatable(ts) if not mt then return "no mt" end local t = {} for k, v in pairs(mt) do t[#t+1] = tostring(k) .. ":" .. type(v) end return t
-- ## session metatable
local mt = getmetatable(session) if not mt then return "no mt" end local t = {} for k, v in pairs(mt) do t[#t+1] = tostring(k) .. ":" .. type(v) end table.sort(t) return t
-- ## session __index
local mt = getmetatable(session) local idx = mt and mt.__index if type(idx) ~= "table" then return type(idx) end local t = {} for k, v in pairs(idx) do t[#t+1] = tostring(k) end table.sort(t) return t
-- ## game / system / console types
return { game = type(game), system = type(system), console = type(console), condition = type(condition), mods = type(mods), TextSources = type(TextSources) }
-- ## system keys
local t = {} for k, v in pairs(system) do t[#t+1] = tostring(k) .. ":" .. type(v) end table.sort(t) return t
-- ## participant / selection basics
return { pid = ts.Participants.GetCurrentParticipantID and ts.Participants.GetCurrentParticipantID() or "?", sel = ts.Selection.Object.GUID, selName = ts.Selection.Object.Text }
