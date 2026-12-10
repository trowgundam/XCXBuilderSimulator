using XCXBuilderSimulator.Shared;

using Element = XCXBuilderSimulator.Shared.Attribute;

namespace XCXBuilderSimulator.Web.Components;

public enum IconKind
{
    Pilot, Skell, Target, Records, Sword, Impact, Knife, TwinBlades, Polearm, Shield, Saber, Rifle, Scope, Pistols,
    Gatling, Raygun, Launcher, Helmet, Armor, Gauntlet, Boots, Sidearm, Shoulder, Back, Mount, Spare, Pulse,
    Debuff, Aura, Skill, Socket, Physical, Beam, Ether, Thermal, Electric, Gravity, Download, Upload, Vitals, Copy, Close,
}

internal static class BuildIcons
{
    public static IconKind Gear(GearSlot slot, int weaponType = 0) => slot switch
    {
        GearSlot.Melee or GearSlot.Ranged => Weapon(weaponType, slot == GearSlot.Melee ? IconKind.Sword : IconKind.Rifle),
        GearSlot.Head or GearSlot.SkellHead => IconKind.Helmet,
        GearSlot.Torso or GearSlot.SkellTorso => IconKind.Armor,
        GearSlot.RightArm or GearSlot.LeftArm or GearSlot.SkellRightArm or GearSlot.SkellLeftArm => IconKind.Gauntlet,
        GearSlot.Legs or GearSlot.SkellLegs => IconKind.Boots,
        GearSlot.SidearmLeft or GearSlot.SidearmRight => IconKind.Sidearm,
        GearSlot.ShoulderLeft or GearSlot.ShoulderRight => IconKind.Shoulder,
        GearSlot.BackLeft or GearSlot.BackRight => IconKind.Back,
        GearSlot.ArmLeft or GearSlot.ArmRight => IconKind.Mount,
        _ => IconKind.Spare,
    };

    public static IconKind Art(ArtDefinition art) => art.Category switch
    {
        ArtCategory.Melee or ArtCategory.Ranged when art.Attribute is >= Element.Beam and <= Element.Gravity =>
            AttributeIcon(art.Attribute),
        ArtCategory.Melee when art.WeaponType is >= 1 and <= 6 or 13 => IconKind.Impact,
        ArtCategory.Melee => Weapon(art.WeaponType, IconKind.Sword),
        ArtCategory.Ranged => Weapon(art.WeaponType, IconKind.Rifle),
        ArtCategory.Support => IconKind.Pulse,
        ArtCategory.Debuff => IconKind.Debuff,
        ArtCategory.Aura => IconKind.Aura,
        _ => IconKind.Target,
    };

    public static IconKind AttributeIcon(Element attribute) => attribute switch
    {
        Element.Physical => IconKind.Physical,
        Element.Beam => IconKind.Beam,
        Element.Ether => IconKind.Ether,
        Element.Thermal => IconKind.Thermal,
        Element.Electric => IconKind.Electric,
        Element.Gravity => IconKind.Gravity,
        _ => IconKind.Target,
    };

    private static IconKind Weapon(int type, IconKind fallback) => type switch
    {
        1 => IconKind.Rifle, 2 => IconKind.Scope, 3 => IconKind.Pistols, 4 => IconKind.Gatling,
        5 => IconKind.Raygun, 6 or 13 => IconKind.Launcher, 7 => IconKind.Sword, 8 => IconKind.Polearm,
        9 => IconKind.TwinBlades, 10 => IconKind.Shield, 11 => IconKind.Knife, 12 => IconKind.Saber,
        _ => fallback,
    };
}
