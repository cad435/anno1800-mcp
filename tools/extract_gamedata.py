"""Erzeugt gamedata.json aus assets.xml + texts_german/english.xml (aus den RDA-Archiven entpackt).

Aufruf: python -I extract_gamedata.py <assets.xml> <texts_german.xml> <texts_english.xml> <out.json> [<presets.json>]
        python -I extract_gamedata.py --add-presets <presets.json> <gamedata.json>   (nur Gebäudegrößen ergänzen)

Inhalt:
  names:       GUID -> {t: Template, n: interner Name, de, en}  (nur Assets mit Text, ohne Text/Audio/Quest-Kram)
  products:    GUID -> {category, price, civ, region, storage}
  population:  GUID -> {needs: [{product, supplyWeight, moneyValue, happiness, noWeightPop}], category}
  factories:   GUID -> {inputs: [{product, amount}], outputs: [{product, amount}], cycle, region, workforce}
  residences:  GUID -> {population: GUID}
  buildings:   GUID -> {w, h, ident, icon}  Grundfläche in Tiles aus den Anno-Designer-Presets (BuildBlocker x/z)
Vererbung über BaseAssetGUID wird für Template und die genutzten Abschnitte aufgelöst.
"""
import json
import sys
import xml.etree.ElementTree as ET

SKIP_TEMPLATES = {
    "Text", "Audio", "AudioText", "TextPool", "Icon", "InfoTip", "CharacterNotification",
}
SKIP_PREFIXES = ("Action", "Condition", "Quest", "A7_Quest", "Tutorial", "Expedition", "Newspaper", "Reward",
                 "Trigger", "AutoCreate", "PreCondition", "ObjectFilter", "Select", "Fake", "StatusQuo", "Switch")


def load_texts(path):
    texts = {}
    for _, el in ET.iterparse(path, events=("end",)):
        # Äußeres <Text> hat ein <GUID>-Kind; das innere <Text> (der String) darf vorher nicht geleert werden.
        if el.tag == "Text" and el.find("GUID") is not None:
            g, t = el.findtext("GUID"), el.findtext("Text")
            if g and t:
                texts[int(g)] = t
            el.clear()
    return texts


def i(el, path, default=None):
    v = el.findtext(path) if el is not None else None
    try:
        return int(v) if v not in (None, "") else default
    except ValueError:
        try:
            return float(v)
        except ValueError:
            return default


def items(el, path, fields):
    out = []
    node = el.find(path) if el is not None else None
    if node is None:
        return None
    for it in node.findall("Item"):
        out.append({k: i(it, src) for k, src in fields.items()})
    return out


def load_presets(path):
    """Gebäudegrößen aus Anno Designer presets.json (github.com/AnnoDesigner/anno-designer, Releases)."""
    data = json.load(open(path, encoding="utf-8"))
    out = {}
    for b in data["Buildings"]:
        if b.get("Guid") and b.get("BuildBlocker"):
            out[str(b["Guid"])] = {"w": b["BuildBlocker"]["x"], "h": b["BuildBlocker"]["z"],
                                   "ident": b.get("Identifier"), "icon": (b.get("IconFileName") or "").replace(".png", "") or None}
    return out


def main():
    if sys.argv[1] == "--add-presets":
        presets_path, out_path = sys.argv[2:4]
        out = json.load(open(out_path, encoding="utf-8"))
        out["buildings"] = load_presets(presets_path)
        with open(out_path, "w", encoding="utf-8") as f:
            json.dump(out, f, ensure_ascii=False, separators=(",", ":"))
        print(f"buildings={len(out['buildings'])} -> {out_path}")
        return
    assets_path, de_path, en_path, out_path = sys.argv[1:5]
    de, en = load_texts(de_path), load_texts(en_path)
    print(f"Texte: de={len(de)} en={len(en)}")

    raw = {}  # GUID -> dict mit Rohdaten (None = nicht gesetzt, für Vererbung)
    count = 0
    for _, el in ET.iterparse(assets_path, events=("end",)):
        if el.tag != "Asset":
            continue
        count += 1
        values = el.find("Values")
        guid = i(values, "Standard/GUID") if values is not None else None
        if guid is None:
            el.clear()
            continue
        r = {
            "t": el.findtext("Template"),
            "base": i(el, "BaseAssetGUID"),
            "n": values.findtext("Standard/Name"),
        }
        p = values.find("Product")
        if p is not None:
            r["product"] = {"category": i(p, "ProductCategory"), "price": i(p, "BasePrice"),
                            "civ": i(p, "CivLevel"), "region": p.findtext("AssociatedRegion"),
                            "storage": p.findtext("StorageLevel")}
        pl = values.find("PopulationLevel7")
        if pl is not None:
            r["needs"] = items(pl, "PopulationInputs", {
                "product": "Product", "supplyWeight": "SupplyWeight", "moneyValue": "MoneyValue",
                "happiness": "HappinessValue", "noWeightPop": "NoWeightPopulationCount"})
            r["popCategory"] = pl.findtext("CategoryIcon")
        fb = values.find("FactoryBase")
        if fb is not None:
            r["inputs"] = items(fb, "FactoryInputs", {"product": "Product", "amount": "Amount"})
            r["outputs"] = items(fb, "FactoryOutputs", {"product": "Product", "amount": "Amount"})
            r["cycle"] = i(fb, "CycleTime")
        wf = values.find("FactoryBase/NeededWorkforce") if fb is not None else None
        if values.find("Building") is not None:
            r["region"] = values.findtext("Building/AssociatedRegions")
        res = values.find("Residence7")
        if res is not None:
            r["population"] = i(res, "PopulationLevel7")
        r["workforce"] = items(values, "WorkforceConsumer/Consumption" if values.find("WorkforceConsumer") is not None else "__none__",
                               {"workforce": "Workforce", "amount": "Amount"})
        raw[guid] = r
        el.clear()
    print(f"Assets gelesen: {count}, mit GUID: {len(raw)}")

    def resolve(guid, key, depth=0):
        r = raw.get(guid)
        if r is None or depth > 20:
            return None
        v = r.get(key)
        if v is not None:
            return v
        return resolve(r["base"], key, depth + 1) if r.get("base") else None

    names, products, population, factories, residences = {}, {}, {}, {}, {}
    for guid, r in raw.items():
        t = resolve(guid, "t")
        txt_de, txt_en = de.get(guid), en.get(guid)
        if t and t not in SKIP_TEMPLATES and not t.startswith(SKIP_PREFIXES) and (txt_de or txt_en):
            names[guid] = {"t": t, "n": r.get("n"), "de": txt_de, "en": txt_en}
        if t == "Product" or r.get("product"):
            pr = resolve(guid, "product")
            if pr:
                products[guid] = pr
        if t and t.startswith("PopulationLevel"):
            needs = resolve(guid, "needs")
            if needs:
                population[guid] = {"needs": needs, "category": resolve(guid, "popCategory")}
        outs = resolve(guid, "outputs")
        if outs:
            factories[guid] = {"t": t, "inputs": resolve(guid, "inputs") or [], "outputs": outs,
                               "cycle": resolve(guid, "cycle"), "region": resolve(guid, "region"),
                               "workforce": resolve(guid, "workforce")}
        popg = resolve(guid, "population")
        if popg and t and "Residence" in t:
            residences[guid] = {"population": popg}

    out = {"source": assets_path, "names": names, "products": products, "population": population,
           "factories": factories, "residences": residences}
    if len(sys.argv) > 5:
        out["buildings"] = load_presets(sys.argv[5])
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, separators=(",", ":"))
    print(f"names={len(names)} products={len(products)} population={len(population)} "
          f"factories={len(factories)} residences={len(residences)} -> {out_path}")


if __name__ == "__main__":
    main()
