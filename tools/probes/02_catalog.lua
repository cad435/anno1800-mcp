-- ## Katalog aller Klassentabellen in Datei schreiben
local out = {}
local nclasses, nmembers = 0, 0
for k, v in pairs(_G) do
  if type(k) == "string" and type(v) == "table" and k:match("^C.*%*$") then
    local members = {}
    for mk, mv in pairs(v) do members[#members + 1] = tostring(mk) .. ":" .. type(mv) end
    table.sort(members)
    out[#out + 1] = { k, members }
    nclasses = nclasses + 1
    nmembers = nmembers + #members
  end
end
table.sort(out, function(a, b) return a[1] < b[1] end)
local f = io.open(os.getenv("USERPROFILE") .. "\\Documents\\Anno 1800\\mcp-bridge\\catalog.txt", "w")
for _, c in ipairs(out) do
  f:write(c[1], "\n")
  for _, m in ipairs(c[2]) do f:write("    ", m, "\n") end
end
f:close()
return { classes = nclasses, members = nmembers }
-- ## ts-Metatabelle vollständig (Wurzel-Aliase)
local mt = getmetatable(ts) local t = {} for k, v in pairs(mt) do t[#t+1] = tostring(k) .. "=" .. (type(v) == "string" and v or type(v)) end table.sort(t) return t
-- ## Basis: Session, Spieler, Uhr
return {
  sessionGUID = session.getSessionGUID(),
  pid = ts.Participants.GetCurrentParticipantID,
  gameTime = ts.GameClock and ts.GameClock.GameTime,
  selGUID = ts.Selection.Object.GUID,
}
