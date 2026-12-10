"""Format combat facts in the catalog without embedding the game's captions."""

import re

STATS = (
    "Max HP", "Max TP", "Melee accuracy", "Ranged accuracy", "Evasion", "Melee attack",
    "Ranged attack", "Potential", "Defense", "Physical resistance", "Beam resistance",
    "Ether resistance", "Thermal resistance", "Electric resistance", "Gravity resistance",
)
RESISTS = (
    "Stagger", "Flinch", "Topple", "Knockback", "Launch", "Stun", "Sleep", "Taunt", "Control",
    "Virus", "Blackout", "Fatigue", "Slow Arts", "Physical Res Down", "Beam Res Down",
    "Ether Res Down", "Thermal Res Down", "Electric Res Down", "Gravity Res Down", "Time Bomb",
    "Debuff Res Down", "Recovery Down", "Blaze", "Shock", "all debuffs",
)
ELEMENTS = ("physical", "beam", "ether", "thermal", "electric", "gravity")
TRIGGERS = {
    2: "while the enemy is targeting you", 3: "against theroids", 4: "against insectoids",
    5: "against piscinoids", 6: "against humanoids", 7: "against mechanoids",
    8: "against chimeras", 9: "against ultrafauna", 10: "in a melee combo", 11: "in a ranged combo",
    12: "from the front", 13: "from the side", 14: "from behind", 15: "from above",
    17: "against toppled enemies", 18: "while the enemy is bound", 20: "against sleeping enemies",
    22: "against enemies with Blaze", 23: "against enemies with Shock", 24: "against taunted enemies",
    34: "during rain", 55: "on hit", 56: "on a critical hit", 63: "on melee attacks",
    64: "on ranged attacks", 65: "on melee auto-attacks", 66: "on ranged auto-attacks",
    67: "on auto-attacks", 68: "when using a melee Art", 69: "when using a ranged Art",
    71: "when using an Art", 75: "at night", 76: "on the opening Art", 77: "when taunted",
    78: "when toppled", 79: "when stunned", 83: "from weather", 84: "from spikes",
    86: "from terrain", 87: "with an active aura", 88: "when using a melee Art from behind",
    89: "when activating an aura at 50% HP or less", 91: "on receiving your own buff or aura",
    93: "with a melee weapon drawn", 94: "with a ranged weapon drawn", 95: "with a shield drawn",
    96: "within enemy melee range", 98: "when reflecting an attack", 100: "against homing attacks",
    101: "with Morale", 102: "after losing your Skell in the same fight",
    104: "when fighting at least two enemies", 105: "while sprinting", 106: "in Skell vehicle mode",
    107: "during Overdrive", 108: "when using an Art during Overdrive", 113: "on a green Art in Overdrive",
    114: "on a blue Art in Overdrive", 115: "when activating an aura",
}
ROMAN = ("", "I", "II", "III", "IV", "V", "VI")


def describe_effect(row, statuses, voice_names, skell=False):
    kind, group, condition = (row[key] for key in ("type", "enhanceType", "condition"))
    a, b, chance = (row[key] for key in ("param1", "param2", "ratio"))
    trigger = TRIGGERS.get(condition, "")
    resource = "GP" if skell else "TP"

    def qualified(text):
        return f"{text} {trigger}".rstrip()

    def status(id_):
        return statuses.get(id_, "status effect")

    def tier(level):
        return ROMAN[level] if 0 < level < len(ROMAN) else str(level)

    def proc(text):
        return f"{chance}% chance: {text}" if chance < 100 else text.capitalize()

    if kind in (1, 2, 4) and 0 <= a < len(STATS):
        stat = "Max GP" if a == 1 and (skell or kind == 4) else STATS[a]
        unit = "%" if kind in (2, 4) and a < 9 else ""
        if kind == 2 and condition == 100:
            return f"Skell evasion +{b}% versus homing attacks"
        return qualified(f"{stat} +{b:,}{unit}" + (" while piloting a Skell" if kind == 4 else ""))
    if kind == 1 and 15 <= a < 15 + len(RESISTS):
        return f"Resistance to {RESISTS[a - 15]} +{b}"
    if kind == 4 and a == 43:
        return f"Skell attack and accuracy (melee and ranged), potential, and evasion +{b}%"
    if kind == 19 and 57 <= condition <= 62:
        return f"{ELEMENTS[condition - 57].capitalize()} damage +{a}%"
    if kind == 19 and condition in (65, 66, 84, 85):
        damage = {65: "Melee auto-attack", 66: "Ranged auto-attack", 84: "Spike", 85: "Reflection"}[condition]
        return f"{damage} damage +{a}%"
    if kind == 34:
        return {
            10: f"Restore {a}% HP on entering Overdrive", 11: f"Restore {a}% frame HP on entering Overdrive",
            14: f"Allies you revive recover {a}% more HP", 15: f"Recover {a}% more HP when revived",
            17: qualified(f"Restore {a}% of your HP"),
        }.get(group, f"Restore {a}% of the target's HP")
    if kind == 47:
        if group in (10, 11):
            trigger = "on entering Overdrive"
        elif group == 16:
            trigger = "on overdrive color bonus"
        elif group == 19:
            trigger = "when breaking an enemy appendage"
        elif condition == 1 and group == 5:
            trigger = "to the target"
        elif condition == 53:
            trigger = "to party members fighting on foot"
        elif condition == 83:
            trigger = "when taking weather damage"
        return qualified(f"Gain {a:,} {resource}")
    if kind == 55:
        if group == 4:
            return f"Max Skell fuel +{a:,}"
        if group == 11:
            trigger = "on entering Overdrive"
        return qualified(f"Recover {a:,} fuel")
    if kind == 79:
        typed = "your Art's " if condition != 103 else ""
        return f"Extend {typed}{status(a)} by {b} s"
    if kind in (32, 33):
        action = "inflict" if kind == 32 else "gain"
        return proc(qualified(f"{action} {status(a)} {tier(b)}"))
    if kind == 41:
        damage = {83: "Weather damage", 86: "Terrain damage", 106: "Main body damage"}.get(condition, "Damage taken")
        return qualified(f"{damage} −{a}%") if condition not in (83, 86) else f"{damage} −{a}%"

    details = {
        6: f"Equipped weapon power +{a}%",
        7: f"Weapon stability spread narrows by {a}%",
        8: f"Weapon stability spread widens by {a}%",
        9: f"Skell rifle magazine +{a}",
        10: f"Skell missile magazine +{a}",
        11: f"Auto-attack cooldown −{a}%",
        12: f"Ranged weapon magazine +{a}",
        14: f"Ranged weapon reach +{a} m",
        15: qualified(f"Art cooldown −{a}%"),
        16: f"Ranged auto-attack cooldown −{a}%",
        17: f"Melee auto-attack cooldown −{a}%",
        18: f"Skell weapon cooldown −{a}%",
        19: qualified(f"Damage +{a}%"),
        20: f"Up to +{a}% damage as your HP falls",
        21: f"Up to +{a}% damage as your HP rises",
        22: f"Damage +{a}% per debuff on the target",
        24: qualified(f"Melee Art damage +{a}%"),
        26: qualified(f"Melee damage +{a}%"),
        27: qualified(f"Ranged damage +{a}%"),
        28: proc(qualified(f"appendage damage +{a}%")),
        29: f"Appendage damage +{a}% per debuff on the target",
        30: f"Ether attacks deal +{a}% damage to the body and bypass appendage damage",
        31: qualified(f"Electric damage +{a}%"),
        35: proc(qualified(f"restore {a:,} HP")),
        36: qualified(f"Restore {a}% HP to all Skell appendages") + (" on entering Overdrive" if group == 11 else ""),
        42: proc(qualified(f"appendage damage taken −{a}%")),
        43: f"Equipped appendage HP +{b:,}",
        45: f"Secondary Art cooldown −{a}%",
        46: f"{voice_names.get(a, 'Soul Voice')} trigger chance +{b}%",
        48: qualified(f"Gain {a} {resource}. Gain {2 * a} with an active aura."),
        49: f"Overdrive count +{a} {trigger or 'on activation'}",
        50: f"Ground Overdrive duration +{a} s",
        51: {4: "Ignore dense fog effects"}.get(a, "Weather immunity"),
        52: qualified(f"Melee and ranged accuracy +{a}%"),
        53: qualified(f"Melee attack and accuracy +{a}%"),
        59: proc(qualified(f"recover HP equal to {a}% of damage dealt")),
        61: qualified(f"Evasion +{a}%"),
        62: qualified(f"Critical chance +{a}%"),
        64: f"Enemy visual detection range −{a}%",
        65: f"Enemy hearing range −{a}%",
        66: f"Character experience +{a}%",
        67: f"Item drop rate +{a}%",
        68: f"{a}% chance to evade spike damage",
        69: f"Enemy appendage hardness −{a} tier",
        70: f"Recover {a} additional fuel per second while binding an enemy",
        71: f"Skell fuel efficiency +{a}%",
        72: f"Recover {a} additional fuel every 10 s while parked",
        73: f"Reflect {ELEMENTS[a - 1] if 1 <= a <= 6 else 'attribute'} damage while a Reflect Art is active",
        74: f"{chance}% chance to bypass {ELEMENTS[a - 1] if 1 <= a <= 6 else 'attribute'} reflection",
        75: f"Critical chance +{a}% at or below 50% HP, +{2 * a}% at or below 25% HP",
        76: f"Skell Art fuel cost −{a}%",
        77: f"Gain {a} {resource} per Morale level",
        78: "Ignore the target's attribute resistance",
        80: f"Aura duration +{a} s",
        81: f"Buff duration +{b} s for your support Arts",
        83: f"Incoming debuff duration −{a}%",
        86: "Remove one random buff from the target",
        89: qualified(f"Debuff resistance +{b}%"),
        90: f"Target {status(a)} resistance −{b}%",
        91: qualified(f"Target debuff resistance −{b}%") + (" on hit" if condition == 1 else ""),
        92: qualified(f"Stagger, Topple, Knockback, and Launch resistance +{b}"),
        93: qualified(f"Sleep, Control, and Slow Arts resistance +{a}"),
        94: f"Target Control resistance −{a}%. Control tier +{b}.",
        95: f"{a}% chance to leave a sleeping enemy asleep {trigger or 'when hit'}",
        96: f"Party TP +{a} on entering Overdrive",
        97: f"Reflection damage +{a}%",
        98: f"{chance}% chance to deal electric spike damage when hit",
        100: f"All Abilities Up {tier(a)} for enemies you control",
        102: f"Damage Armor absorption +{a}%",
        103: qualified(f"Critical chance +{a}%"),
        104: f"Recover {a}% HP and {b}% TP, with a chance to destroy the target",
        106: f"Damage +{a}% per Skell appendage lost",
        107: f"Evasion +{a}% per Skell appendage lost",
        108: f"Gain {a} GP on losing a Skell appendage, with no GP penalty",
        109: f"Consume your current aura for {a:,} TP",
        110: f"Blaze damage +{a}%",
        111: f"Skell Overdrive sustain rate +{a}%",
        114: f"Target aura duration −{a} s",
        137: None,
        139: f"Clear the target's debuffs and gain {a} TP per tier removed",
        140: f"Spread non-reaction debuffs within {b} m. {a}% chance to raise a debuff's tier.",
        141: f"{chance}% chance to gain {a} TP when hit",
        142: f"{chance}% chance to recover {a} HP when hit",
    }
    return details.get(kind)


CAPTION_CONDITIONS = {
    "AFTER LOSING SKELL": "after losing your Skell",
    "DURING RAIN": "in rain", "FROM ABOVE": "from above", "FROM BEHIND": "from behind",
    "FROM THE FRONT": "from the front", "FROM THE SIDE": "from the side",
    "IN MELEE COMBOS": "in a melee combo", "WITH MORALE": "with Morale",
    "VS. BLAZED TARGETS": "against targets with Blaze", "VS. BOUND TARGETS": "against bound targets",
    "VS. HUMANOIDS": "against humanoids", "VS. INSECTOIDS": "against insectoids",
    "VS. MECHANOIDS": "against mechanoids",
    "VS. SHOCKED TARGETS": "against targets with Shock", "VS. TOPPLED TARGETS": "against toppled targets",
    "VS. ULTRAFAUNA": "against ultrafauna", "WHEN IN SKELL": "while piloting a Skell",
    "WHEN TARGETED": "when the enemy is targeting you", "WITH AN AURA": "with an active aura",
}
CAPTION_EXCEPTIONS = {
    "adds aoe to melee aas": "Melee auto-attacks gain a blast radius",
    "auto-revives on incapacitation": "Automatic revival when incapacitated",
    "bypasses all attribute resistances": "Ignores all attribute resistance",
    "continually reduces hp": "Drains HP over time",
    "continually restores hp": "HP regeneration",
    "disables enemy detection": "Prevents enemies from detecting you",
    "enables counter spike damage": "Counter spike activates",
    "enables proximity spike damage": "Proximity spike activates",
    "ensures special effect of next positional or combo-based art": "Next Art satisfies its positional or combo trigger",
    "expands area-of-effect attack range": "Wider area-of-effect attacks",
    "halves current hp to boost tp by 1000": "Trade half your current HP for 1,000 TP",
    "thermal res down": "Applies Thermal Res Down",
    "higher hp = higher damage": "Damage scales with remaining HP",
    "increases damage taken": "Increased incoming damage",
    "lower hp = higher damage": "Damage increases as HP falls",
    "more debuffs on target = higher damage": "Damage increases for each target debuff",
    "negates damage reflection": "Bypasses damage reflection",
    "physical res down": "Applies Physical Res Down",
    "randomly removes one buff from the target": "Dispel one random target buff",
    "raises enemy level": "Increase the target's level",
    "removes enemy debuffs and boosts tp based on debuff tiers": "Clear enemy debuffs for TP based on their tiers",
    "revives random incapacitated ally": "Revive one random downed ally",
    "seizes control of the targeted enemy and turns it into an ally": "Take control of the enemy as an ally",
    "shortens aura effect time": "Shorter aura duration",
    "sometimes destroys the target": "Chance to destroy the target",
    "sometimes raises treasure rank": "Chance to improve treasure rank",
    "spreads debuff effects other than reactions": "Spread debuffs other than reactions",
    "spreads status debuffs": "Spreads the target's debuffs",
    "swaps current hp and tp": "Exchange current HP and TP",
}


def art_mechanics(caption):
    clean = re.sub(r"^\([^)]*\)\s*", "", " ".join(caption.split()))
    description = []
    for fragment in re.split(r"\s+\+\s+", clean):
        clause = fragment.strip().rstrip(".")
        if not clause:
            continue
        condition = ""
        if ":" in clause and clause.split(":", 1)[0] in CAPTION_CONDITIONS:
            heading, clause = clause.split(":", 1)
            condition = " " + CAPTION_CONDITIONS[heading]
            clause = clause.strip()
        lower = clause.lower()
        if lower in CAPTION_EXCEPTIONS:
            summary = CAPTION_EXCEPTIONS[lower]
        elif lower.startswith("deals "):
            summary = clause[6:].capitalize()
            summary = re.sub(r"\. Lower HP = higher damage", ". Damage increases as HP falls", summary, flags=re.I)
        elif lower.startswith("delivers continual "):
            summary = clause[19:].removesuffix(" for a fixed period").capitalize() + " over time"
        elif lower.startswith("inflicts "):
            summary = "Applies " + clause[9:]
        elif lower.startswith("grants total evasion"):
            summary = "Evade all attacks" + clause[len("grants total evasion"):]
        elif lower.startswith("grants "):
            summary = "Provides " + clause[7:]
        elif lower.startswith("boosts "):
            summary = clause[7:].replace("AAs", "auto-attacks") + " increase"
        elif lower.startswith("reduces "):
            summary = clause[8:].replace("secondary CD", "secondary cooldown").replace("double cooldown", "secondary cooldown") + " reduction"
        elif lower.startswith("restores "):
            resource, _, when = clause[9:].partition(" when ")
            summary = resource + " recovery" + (" when " + when if when else "")
        elif lower.startswith("nullifies "):
            summary = "Immunity to " + clause[10:]
        elif lower.startswith("reflects "):
            summary = clause[9:] + " reflected"
        elif lower == "removes debuffs":
            summary = "Debuff cleanse"
        elif lower == "absorbs fuel":
            summary = "Steal fuel"
        elif lower == "consumes aura to yield tp":
            summary = "Trade your aura for TP"
        elif lower.startswith("raises critical power"):
            summary = "Critical Power tier increase"
        else:
            raise ValueError(f"Unrecognized Art mechanic: {fragment}")
        description.append(summary[0].upper() + summary[1:] + condition)
    return description
