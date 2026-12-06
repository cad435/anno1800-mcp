# Idee: SpaceMouse als Kamerasteuerung für Anno 1800

Stand: 2026-11-30, Ideenskizze.

> **Umgesetzt** als eigenes Projekt (SpaceMouseCam).
> Gewählt wurde keiner der drei Wege unten, sondern ein vierter: Anno hat am PC eine eingebaute Controller-Steuerung,
> die Mod meldet die SpaceMouse als virtuellen XInput-Controller (Proxy-`xinput9_1_0.dll` im Spielordner).

## Ziel

3Dconnexion-SpaceMouse als zusätzliche Eingabe: Schieben = Kamera verschieben, Drehen um die Hochachse = Kamera drehen,
Ziehen/Drücken = Zoom, Kippen = Neigung (falls das Spiel freie Neigung zulässt). Maus bleibt für Bauen und Auswählen frei.

## Wege

| Weg | Wie | Latenz | Aufwand |
|---|---|---|---|
| **A: Eingabe-Simulation** (empfohlen für den Anfang) | Externe App liest die SpaceMouse (3Dconnexion-SDK oder HID-Rohdaten) und erzeugt Tastatur-/Maus-Eingaben fürs Spiel (WASD/Pfeile, Q/E drehen, Mausrad zoomen). Analoge Achsen → proportional: Tastendruckdauer bzw. Mausrad-Schritte pro Zeit | gering (direkt) | klein, kein Eingriff ins Spiel |
| B: Lua-Bridge | Kamera per Lua setzen (`session.setCameraToObjectPosAndRot`, `ts.SessionCamera`, `session.cameraFOV`) | ~100 ms Tick + Datei-IPC → ruckelig | mittel, Kamera-Funktionen erst erforschen |
| C: DLL-Hook | Kamera-Update im Spiel direkt mit Achswerten füttern | minimal, butterweich | groß (Reverse Engineering), bricht bei Updates |

## Offene Punkte

- Weg A: Erkennt das Spiel simulierte Eingaben (SendInput) im Vollbild zuverlässig? Proportionale Geschwindigkeit
  über Tasten nur grob, Mausrad-Zoom fein genug?
- Konflikt mit dem 3Dconnexion-Treiber (3DxWare), der selbst Tasten-Mappings anbietet. Evtl. reicht schon ein
  Profil in 3DxWare ohne eigene App.
- Weg B nur, wenn A zu grob ist. Weg C nur zusammen mit einem ohnehin geplanten Hook (siehe CityFlow/Layout-Rückschreiben).
