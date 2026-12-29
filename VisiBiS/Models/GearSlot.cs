namespace VisiBiS.Models;

public enum GearSlot
{
    Weapon = 0,
    OffHand = 1,
    Head = 2,
    Body = 3,
    Hands = 4,
    Legs = 5,
    Feet = 6,
    Ears = 7,
    Neck = 8,
    Wrists = 9,
    RingLeft = 10,
    RingRight = 11,
}

public static class GearSlotExtensions
{
    public static readonly GearSlot[] OrderedSlots =
    [
        GearSlot.Weapon,
        GearSlot.OffHand,
        GearSlot.Head,
        GearSlot.Body,
        GearSlot.Hands,
        GearSlot.Legs,
        GearSlot.Feet,
        GearSlot.Ears,
        GearSlot.Neck,
        GearSlot.Wrists,
        GearSlot.RingLeft,
        GearSlot.RingRight,
    ];

    public static string ToDisplayName(this GearSlot slot) => slot switch
    {
        GearSlot.Weapon => "Weapon",
        GearSlot.OffHand => "Off-Hand",
        GearSlot.Head => "Head",
        GearSlot.Body => "Body",
        GearSlot.Hands => "Hands",
        GearSlot.Legs => "Legs",
        GearSlot.Feet => "Feet",
        GearSlot.Ears => "Earrings",
        GearSlot.Neck => "Necklace",
        GearSlot.Wrists => "Bracelet",
        GearSlot.RingLeft => "Ring (L)",
        GearSlot.RingRight => "Ring (R)",
        _ => slot.ToString(),
    };

    public static bool TryParseXivGearSlot(string key, out GearSlot slot)
    {
        switch (key.Trim().ToLowerInvariant())
        {
            case "weapon":
                slot = GearSlot.Weapon;
                return true;
            case "offhand":
                slot = GearSlot.OffHand;
                return true;
            case "head":
                slot = GearSlot.Head;
                return true;
            case "body":
                slot = GearSlot.Body;
                return true;
            case "hand":
            case "hands":
                slot = GearSlot.Hands;
                return true;
            case "legs":
                slot = GearSlot.Legs;
                return true;
            case "feet":
                slot = GearSlot.Feet;
                return true;
            case "ears":
            case "ear":
                slot = GearSlot.Ears;
                return true;
            case "neck":
                slot = GearSlot.Neck;
                return true;
            case "wrist":
            case "wrists":
                slot = GearSlot.Wrists;
                return true;
            case "ringleft":
            case "fingerl":
                slot = GearSlot.RingLeft;
                return true;
            case "ringright":
            case "fingerr":
                slot = GearSlot.RingRight;
                return true;
            default:
                slot = default;
                return false;
        }
    }
}
