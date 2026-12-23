#!/usr/bin/env python3
"""Project local Definitive Edition 2.0.0 cartridge data into the simulator catalog."""

import argparse
import json
import re
from itertools import product
from pathlib import Path

from describe_effects import describe_effect
from project_english import project_english

OUTPUT = Path(__file__).resolve().parents[1] / "Shared" / "Data" / "catalog.json"
STAT_KEYS = ("HpMax", "PowFight", "PowShoot", "DexFight", "DexShoot", "Dodge", "PowMind")
RESISTANCE_KEYS = ("RstPhysics", "RstBeam", "RstDM", "RstFire", "RstVolt", "RstGravity")
GROUND_ARMOR_SLOTS = ("Head", "Torso", "RightArm", "LeftArm", "Legs")
SKELL_ARMOR_SLOTS = ("SkellHead", "SkellTorso", "SkellRightArm", "SkellLeftArm", "SkellLegs")
TABLES = (
    "DRP_ItemTable", "DRP_AffixTable", "DRP_AffixSlotTable", "DRP_GoldBoxTable", "DRP_SilverBoxTable",
    *(f"DRP_{kind}Table_{rank}" for kind in ("PcWpn", "PcArmor", "DlWpn", "DlArmor") for rank in ("Gold", "Silver")),
    "AMR_PcList", "AMR_DlList", "WPN_PcList", "WPN_DlList", "CHR_ClassInfo",
    "BTL_GrowParams", "BTL_ArtsList", "BTL_PcArtsInfo", "BTL_DlArtsList", "BTL_SkillClass",
    "BTL_BuffList", "BTL_BufEffList", "BTL_Enhance", "BTL_ItemSkill_inner",
    "BTL_ItemSkill_doll", "CHR_DlList", "DEF_DlList", "CHR_EnList", "CHR_EnParam",
    "CHR_EnParamRev", "CHR_EnParamTable", "RSC_EnList", "BTL_GearBasic",
    "BTL_SoulData", "BTL_SoulTrigger", "BTL_SoulArts", "BTL_BuffWeatherList",
    "BTL_GearColor", "BTL_DrBonus", "BTL_AtkAtrRev", "BTL_SystemList", "BTL_DollGearList", "BTL_DollGearSec",
    "SHP_ItemSkill_inner", "SHP_ItemSkill_doll", "FLD_WeatherAsset",
)
LOCALIZED_TABLES = (
    "WPN_PcList_ms", "WPN_DlList_ms", "AMR_PcList_ms", "AMR_DlList_ms", "CHR_EnList_ms",
    "CHR_ClassList_ms", "CHR_DlList_ms", "BattleSkill_ms", "BattleSkill_DL_ms",
    "BTL_SkillClass_ms", "BTL_SoulVoiceSystem", "BTL_Enhance_ms", "FLD_WeatherNameList_ms", "wpnpc_catlist_ms",
)


def load_tables(root):
    return {name: json.loads((root / folder / f"{name}.json").read_text())["rows"]
            for folder, names in (("common", TABLES), ("common_ms", LOCALIZED_TABLES)) for name in names}


def indexed(rows):
    return {row["$id"]: row for row in rows}


def names(tables, name):
    return {row["$id"]: row["name"].strip() for row in tables[name] if row["name"].strip()}


def values(row, keys):
    return [row[key] for key in keys]


def array(row, key, count):
    return [row[f"{key}[{i}]"] for i in range(count)]


def skell_weapon_slots(row):
    slots = {
        1: ("SidearmLeft", "SidearmRight"),
        2: ("ShoulderLeft", "ShoulderRight"),
        3: ("ShoulderRight",),
        4: ("BackLeft", "BackRight"),
        5: ("BackRight",),
        6: ("ArmLeft", "ArmRight"),
        7: ("SpareLeft", "SpareRight"),
    }.get(row["TypeWpn2"], ("BackRight",) if row["TypeWpn"] == 1 else ("ShoulderRight",))
    if len(slots) == 2 and row["TypeWpn2"] in (2, 4):
        return tuple(slot for slot, side in zip(slots, "LR") if row[f"{side}BodyRscID"])
    return slots


def occupied_mounts(row):
    return [slot for suffix, slot in (("BackL", "BackLeft"), ("BackR", "BackRight"),
                                     ("SideL", "ShoulderLeft"), ("SideR", "ShoulderRight"))
            if row.get(f"Hanger({suffix})")]


def trait_drops(tables):
    # 0x855e0 calls 0x856d0 for gold and silver. Preserve the box and item
    # row together: one equipment ID can occur in several distinct lotteries.
    items = indexed(tables["DRP_ItemTable"])
    counts = indexed(tables["DRP_AffixSlotTable"])
    paths = {}
    pools = {}
    for rank, chances in (("Gold", ((100,), (100, 20), (100, 30, 10))),
                          ("Silver", ((30,), (30, 10), (50, 30, 5)))):
        sources = {v for row in tables[f"DRP_{rank}BoxTable"] for k, v in row.items()
                   if k.startswith("Item_") and v and row[k.replace("Item_", "Lot_")]}
        for kind in ("PcWpn", "PcArmor", "DlWpn", "DlArmor"):
            sources.update(v for row in tables[f"DRP_{kind}Table_{rank}"] for k, v in row.items() if "[" in k and v)
        for source in sorted(sources):
            row = items[source]
            normal, good = row["AffixLot"], row["AffixLotGood"]
            if not normal:
                continue
            category = row["ItemType"]
            prefix = "ga" if category <= 5 else "gw" if category <= 7 else "sa" if category <= 14 else "sw"
            key = f"{prefix}:{row['ItemID']}"
            count = counts[row["AffixNumLotG" if rank == "Gold" else "AffixNumLot"]]
            # 0x873f0 counts independent successful rolls. The count selects
            # one row of the good-pool probabilities at 0x17ed660.
            rolls = [count[f"Lot_{i:02}"] for i in range(1, 5)]
            for size in range(rolls.count(100), sum(p > 0 for p in rolls) + 1):
                assert 1 <= size <= 3 and good
                choices = [(good,) if chance == 100 else (normal, good) for chance in chances[size - 1]]
                paths.setdefault(key, set()).update(product(*choices))
    used = {pool for options in paths.values() for path in options for pool in path}
    for row in tables["DRP_AffixTable"]:
        if row["$id"] in used:
            pools[row["$id"]] = [row[f"AffixID_{i:02}"] for i in range(1, 11)
                                 if row[f"Lot_{i:02}"] and row[f"AffixID_{i:02}"]]
    return pools, {key: sorted(options) for key, options in paths.items()}


def equipment(tables):
    result = []
    for table, prefix in (("WPN_PcList", "gw"), ("AMR_PcList", "ga"),
                          ("WPN_DlList", "sw"), ("AMR_DlList", "sa")):
        localized = names(tables, f"{table}_ms")
        for row in tables[table]:
            id_ = row["$id"]
            name = localized.get(row["Name"])
            if not name or name in ("-", "－", "???"):
                continue
            weapon = prefix in ("gw", "sw")
            if prefix == "gw":
                slots = ["Melee" if row["TypeRange"] == 2 else "Ranged"]
            elif prefix == "sw":
                slots = skell_weapon_slots(row)
            else:
                slots = [(GROUND_ARMOR_SLOTS if prefix == "ga" else SKELL_ARMOR_SLOTS)[row["TypeAmr"] - 1]]

            result.append(dict(
                id=f"{prefix}:{id_}", name=name, slots=slots, level=row["EquLv"],
                weaponType=row["TypeWpn"] if prefix == "gw" else 0,
                attribute=row.get("Atr", 0), damage=row.get("Damage", 0), stability=row.get("Stability", 0),
                accuracy=row.get("DexBonus", 0), magazine=row.get("Magazine", 0),
                recast=row.get("Recast", 0), tp=row.get("DMRatio", 0), attackType=row.get("TypeRange", 0),
                statHp=row.get("Hp", 0), defense=row.get("def", 0),
                resistances=values(row, RESISTANCE_KEYS) if not weapon else None,
                sockets=row["SlotNum"], traits=array(row, "Affix", 3), upgradeBudget=row["AffixCount"],
                artId=row.get("ArtsID", 0) if prefix == "sw" else 0,
                occupies=occupied_mounts(row), frameClass=row.get("GneLv", 0),
                ares=bool(row.get("Flag(Ares)", 0)), armorClass=row.get("ArmLv", 0),
                fullBody=prefix == "ga" and sum(row[f"PartsBit({part})"] for part in
                    ("Head", "Body", "Arm_R", "Arm_L", "Legs")) >= 4,
            ))
    return result


def arts(tables, english):
    ranks = indexed(tables["BTL_PcArtsInfo"])
    cooldown = indexed(tables["BTL_DrBonus"])
    skell_weapon_names = names(tables, "WPN_DlList_ms")
    mounted_art_names = {}
    for weapon in tables["WPN_DlList"]:
        if weapon["ArtsID"] and weapon["TypeWpn2"] != 1 and (name := skell_weapon_names.get(weapon["Name"])):
            mounted_art_names.setdefault(weapon["ArtsID"], name)
    result = []
    for skell, table in ((False, "BTL_ArtsList"), (True, "BTL_DlArtsList")):
        labels = english[table]
        for row in tables[table]:
            id_ = row["$id"]
            name = labels["names"].get(row["Name"])
            if skell and not name:
                name = mounted_art_names.get(id_)
            if not name or (not skell and ranks[id_]["LearnClassLv"] == 99):
                continue
            info = ranks[id_] if not skell else row
            result.append(dict(
                id=("sa" if skell else "ga") + f":{id_}", name=name, skell=skell,
                weaponType=row.get("WpnType", 0), category=row["SoulCode"], action=row["ActType"],
                attribute=row["Atr"], combo=row.get("Combo", 0), fuel=row.get("Fuel", 0),
                buffId=row["Buff"], attackCorrection=row["DexRevise"], cancelFrame=row["CancelFrm"],
                hitFrames=[f for f in (row[f"HitFrm{i}"] for i in range(1, 17)) if f > 0],
                shots=row["ShotNum"], tp=row["DecDmp"], tpGain=row["IncDmp"], motionValue=row["MotionValue"],
                target=labels["targets"].get(row["RangeCaption"], ""),
                description=labels["descriptions"].get(row["Caption"], []),
                cooldownBonuses=[dict(type=b["Type"], stage=b["Pt"], percent=b["Param"]) for b in
                                 (cooldown.get(row.get(f"DrBonus[{i}]", 0)) for i in range(2)) if b],
                artNumber=row["ArtsNo"], lastBuffOnly=bool(row["Flag(LastBuff)"]),
                attackStatDivisor=1 if row["ArtsNo"] else max(1, row["ShotNum"]),
                ranks=[dict(power=info["DmgMgn"], cooldown=info["RecastFrm"],
                            effectId=info["Enhance"], buffTier=info["BuffLv"])] if skell else
                       [dict(power=info[f"DmgMgn[{i}]"], cooldown=info[f"RecastFrm[{i}]"],
                             effectId=info[f"Enhance[{i}]"], buffTier=info[f"BuffLv[{i}]"]) for i in range(5)],
            ))
    return result


def augments(tables):
    result = []
    for group, table, labels_source in (("Ground", "inner", "BattleSkill_ms"),
                                        ("Skell", "doll", "BattleSkill_DL_ms")):
        labels = names(tables, labels_source)
        categories = {}
        for row in tables[f"SHP_ItemSkill_{table}"]:
            flags = [slot for flag, slot in (("wpn", group + "Weapon"), ("arm", group + "Armor"), ("frm", "Frame"))
                     if row[f"check({flag})"]]
            for id_ in range(row["skillTopID"], row["skillTopID"] + row["skillMax"]):
                categories.setdefault(id_, set()).update(flags)
        for row in tables[f"BTL_ItemSkill_{table}"]:
            id_ = row["$id"]
            name = labels.get(row["Name"])
            if name and row["enhanceID"]:
                flags = categories.get(id_, ())
                result.append(dict(id=f"{group[0].lower()}:{id_}", name=name,
                                   slot=next(iter(flags)) if len(flags) == 1 else "Unknown",
                                   effectId=row["enhanceID"],
                                   canUpgrade=bool(row["materialMA[0]"] and row["mctMA[0]"])))
    return result


def skells(tables):
    labels = names(tables, "CHR_DlList_ms")
    overdrive = indexed(tables["BTL_DollGearList"])
    frames = indexed(tables["CHR_DlList"])
    result = []
    for preset in tables["DEF_DlList"]:
        frame = frames.get(preset["Frame"])
        if frame is None:
            continue
        name = labels.get(frame["Name"])
        if not name or preset["Name"] != frame["Name"]:
            continue
        if any(item["id"] == frame["$id"] for item in result):
            continue
        stats = values(frame, ("Hp", "Fight", "Shoot", "DexFight", "DexShoot", "Dodge", "Mind", "Def"))
        mode = overdrive[frame["DollGearID"]]
        effects = [dict(kind=mode[f"job{i:02}"], amount=mode[f"val{i:02}"])
                   for i in range(1, 7) if mode[f"job{i:02}"]]
        result.append(dict(id=frame["$id"], name=name, level=frame["Level"], frameClass=frame["GneLv"],
                           ares=bool(frame["flag(Ares)"]), weight=frame["ArmLv"], stats=stats,
                           sockets=frame["SlotNum"], fuel=frame["FuelMax"], overdrive=frame["DollGearID"],
                           maxGp=mode["MaxPoint"], overdriveCost=mode["ExecPoint"], overdriveEffects=effects,
                           armor=array(preset, "Armor", 5), weapons=array(preset, "Wpn", 10)))
    return sorted(result, key=lambda row: (row["level"], row["name"]))


def soul_voices(tables):
    labels = names(tables, "BTL_SoulVoiceSystem")
    voices = indexed(tables["BTL_SoulData"])
    effects = indexed(tables["BTL_SoulArts"])
    result = []
    for trigger in tables["BTL_SoulTrigger"]:
        id_ = trigger["$id"]
        name = labels.get(trigger["Name"])
        if not name:
            continue
        options = []
        for key in ("Voice1", "Voice2", "Voice3"):
            voice = voices.get(trigger[key])
            action = effects.get(voice["ArtsJob"]) if voice else None
            if action is None:
                continue
            options.append(dict(id=voice["$id"], category=voice["SoulCode"], cooldown=voice["CoolTime"],
                                chance=voice["Ratio"], action=action["ArtsJob"],
                                amount=action["param1"], extra=action["param2"], chanceExtra=action["param3"]))
        if options:
            result.append(dict(id=id_, name=name, options=options))
    return result


def weather(tables):
    text = names(tables, "FLD_WeatherNameList_ms")
    labels = {row["wtr_type"]: text[row["wtr_name"]] for row in tables["FLD_WeatherAsset"] if row["wtr_name"] in text}
    return [dict(id=row["$id"], name=labels.get(row["$id"]) or row["ID"].removeprefix("WEATHER_BUF_").replace("_", " ").title(),
                 effects=[dict(status=row["Buff" + suffix], groundTier=row["Buff" + suffix + "LvPc"],
                               skellTier=row["Buff" + suffix + "LvDl"], enemyTier=row["Buff" + suffix + "LvEn"])
                          for suffix in "ABCDE" if row["Buff" + suffix]])
            for row in tables["BTL_BuffWeatherList"]]

def build_catalog(tables, english, appendages):
    class_names = names(tables, "CHR_ClassList_ms")
    skill_names = names(tables, "BTL_SkillClass_ms")
    buff_names = {int(key): value for key, value in english["statuses"].items() if value}
    buff_magnitudes = indexed(tables["BTL_BufEffList"])
    enemy_names = names(tables, "CHR_EnList_ms")
    params = indexed(tables["CHR_EnParam"])
    resources = indexed(tables["RSC_EnList"])
    def status_name(row):
        status_id, name_id = row["$id"], row["Name"]
        if name_id != 1 or status_id == 1:
            return buff_names.get(name_id, f"Status effect #{status_id}")
        return f"Status effect #{status_id}"

    descriptions = {r["$id"]: status_name(r) for r in tables["BTL_BuffList"]}
    voice_rows = soul_voices(tables)
    voice_names = {r["id"]: r["name"] for r in voice_rows}
    skell_effects = {r["enhanceID"] for r in tables["BTL_ItemSkill_doll"]}
    effect_text = names(tables, "BTL_Enhance_ms")

    def effect_description(row):
        if caption := effect_text.get(row["caption"]):
            for index, field in enumerate(("ratio", "param1", "param2")):
                caption = caption.replace(f"<<enp{index}>>", str(row[field]))
            return " ".join(caption.split())
        return describe_effect(row, descriptions, voice_names, row["$id"] in skell_effects)

    pools, drops = trait_drops(tables)
    base = tables["BTL_GrowParams"][0]
    rows = dict(
        version="Definitive Edition 2.0.0",
        levelOne=values(base, tuple(f"{key}Lv1" for key in STAT_KEYS)),
        levelNinetyNine=values(base, tuple(f"{key}Lv99" for key in STAT_KEYS)),
        weaponTypes={key: value for key, value in names(tables, "wpnpc_catlist_ms").items() if 1 <= key <= 13},
        classes=[dict(id=r["$id"], name=class_names[r["Name"]], skillSlots=r["Slot"],
                      melee=r["NearWeapon"], ranged=r["FarWeapon"],
                      growth=values(r, tuple(f"{key}Coe" for key in STAT_KEYS)))
                 for r in tables["CHR_ClassInfo"] if 1 <= r["$id"] <= 16],
        equipment=equipment(tables), arts=arts(tables, english),
        skills=[dict(id=r["$id"], name=skill_names[r["Name"]], classId=r["OpenClass"],
                     acquiredRank=r["LearnClassLv"], effects=array(r, "Enhance", 5))
                for r in tables["BTL_SkillClass"] if r["Name"] in skill_names and r["Enhance[0]"]],
        augments=augments(tables), traitPools=pools, traitDrops=drops,
        effects=[dict(id=r["$id"], group=r["enhanceType"], type=r["type"], condition=r["condition"],
                      target=r["target"], chance=r["ratio"], amount=r["param1"], extra=r["param2"],
                      cap=r["maxi"], drawnWeaponOnly=bool(r["flag(OnHans)"]), description=effect_description(r))
                 for r in tables["BTL_Enhance"]],
        statuses=[dict(id=r["$id"], name=descriptions[r["$id"]], group=r["BuffGrp"], kind=r["Class"],
                       selectable=(r["Name"] > 1 or r["$id"] == 1) and r["Class"] in (1, 2, 3),
                       priority=r["Priority"], durations=[r[f"Life{i}"] for i in range(1, 7)],
                       effects=[dict(code=buff_magnitudes[e]["ID"],
                                     magnitudes=[buff_magnitudes[e][f"Level{i}"] for i in range(1, 7)],
                                     interval=buff_magnitudes[e]["Interval"])
                                for e in values(r, ("BufEff1", "BufEff2", "BufEff3")) if e in buff_magnitudes])
                  for r in tables["BTL_BuffList"] if r["Name"] in buff_names],
        frames=skells(tables),
        enemies=[],
        enemyLevels=[values(r, tuple(f"{key}Base" for key in STAT_KEYS)) for r in tables["CHR_EnParamTable"]],
        enemyRevisions={r["$id"]: values(r, tuple(f"{key}Rev2" for key in STAT_KEYS))
                        for r in tables["CHR_EnParamRev"]},
        overdrive=values(tables["BTL_GearBasic"][0], ("NeedDM", "Life", "MaxCount", "RecastBase", "RecastAccel")),
        overdriveDamageByArtColor=[0, *[r["Damage"] for r in tables["BTL_GearColor"][:3]]],
        skellOverdrivePhases=[dict(seconds=r["param"], chance=r["Ratio"])
                             for r in sorted(tables["BTL_DollGearSec"], key=lambda row: row["$id"])],
        baseEvasion=tables["BTL_SystemList"][0]["BaseEva"],
        defenseRatios=[r["Ratio"] for r in tables["BTL_AtkAtrRev"] if 1 <= r["$id"] <= 6],
        soulVoices=voice_rows,
        weather=weather(tables),
    )

    for r in tables["CHR_EnList"]:
        name = enemy_names.get(r["Name"])
        param = params.get(r["ParamID"])
        if not name or param is None or not 1 <= r["LvMin"] <= r["LvMax"] <= 99:
            continue
        resource = resources.get(param["ResourceID"], {})
        part_file = str(resource.get("Parts", "")).lower()
        rows["enemies"].append(dict(
            id=r["$id"], name=name, minimumLevel=r["LvMin"], maximumLevel=r["LvMax"],
            tyrant=bool(r["Flag(Named)"]), genus=resource.get("TypeGenus", 0),
            family=resource.get("TypeFamily", 0), defense=param["Def"],
            resistances=values(param, RESISTANCE_KEYS),
            growth=values(param, tuple(f"{key}Rev" for key in STAT_KEYS)),
            revision=r["ParamRev"], parts=appendages.get(part_file, []),
        ))
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tables", type=Path, required=True, help="Local JSON export with common and common_ms directories.")
    parser.add_argument("--appendages", type=Path, help="Local appendage projection from the cartridge's resource archive.")
    parser.add_argument("--output", type=Path, default=OUTPUT)
    args = parser.parse_args()
    appendages = json.loads(args.appendages.read_text()) if args.appendages else {}
    catalog = build_catalog(load_tables(args.tables), project_english(args.tables), appendages)
    for key in ("classes", "equipment", "arts", "skills", "augments", "effects", "statuses", "frames", "enemies"):
        records = catalog[key]
        if not records or len({r["id"] for r in records}) != len(records):
            raise ValueError(f"Missing or duplicate IDs in {key}")
        print(f"{key:12} {len(records):5}")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    temporary = args.output.with_suffix(".tmp")
    temporary.write_text(json.dumps(catalog, separators=(",", ":"), ensure_ascii=False) + "\n")
    temporary.replace(args.output)


if __name__ == "__main__":
    main()
