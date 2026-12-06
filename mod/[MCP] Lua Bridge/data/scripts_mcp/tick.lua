-- MCP Lua Bridge: Notbetrieb. Läuft per Timer-Trigger (assets.xml, GUID 2001009181) etwa jede Sekunde.
-- Tut nichts, solange der Bridge-Thread tickt. Tickt er seit 3 s nicht mehr (Lua-Threads nach einer C++-Ausnahme
-- tot), übernimmt dieses Skript den Takt: mehrere B.step() je Aufruf, damit Anfragen zügig durchlaufen.
local B = g_McpBridge
if not B or not B.step then return end
if B.threadTime and os.time() - B.threadTime < 3 then return end
B.mode = "trigger"
for _ = 1, 10 do B.step() end
