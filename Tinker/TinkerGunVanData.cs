namespace Arise_RTM
{
    /// <summary>A teleport destination used by the gun van picker.</summary>
    public sealed class TinkerLocation
    {
        public string Name;
        public float X, Y, Z;
        public TinkerLocation(string name, float x, float y, float z) { Name = name; X = x; Y = y; Z = z; }
    }

    /// <summary>One weapon/throwable entry of the gun van slot tunables.</summary>
    public sealed class TinkerWeapon
    {
        public int Hash;
        public string Name;
        public TinkerWeapon(int hash, string name) { Hash = hash; Name = name; }
    }

    /// <summary>Static data for the gun van page, extracted from TinkerScripts.lua.</summary>
    public static class TinkerGunVanData
    {
        public static readonly TinkerLocation[] GunVanLocations =
        {
            new TinkerLocation("Paleto Bay", -29.532f, 6435.136f, 31.162f),
            new TinkerLocation("Grapeseed", 1705.214f, 4819.167f, 41.75f),
            new TinkerLocation("Sandy Shores", 1795.522f, 3899.753f, 33.869f),
            new TinkerLocation("Grand Senora Desert", 1335.536f, 2758.746f, 51.099f),
            new TinkerLocation("Vinewood Sign", 795.583f, 1210.78f, 338.962f),
            new TinkerLocation("Chumash", -3192.67f, 1077.205f, 20.594f),
            new TinkerLocation("Paleto Forest", -789.719f, 5400.921f, 33.915f),
            new TinkerLocation("Zancudo River", -24.384f, 3048.167f, 40.703f),
            new TinkerLocation("Power Station", 2666.786f, 1469.324f, 24.237f),
            new TinkerLocation("Lago Zancudo", -1454.966f, 2667.503f, 3.2f),
            new TinkerLocation("Thomson Scrapyard", 2340.418f, 3054.188f, 47.888f),
            new TinkerLocation("El Burro Heights", 1509.183f, -2146.795f, 76.853f),
            new TinkerLocation("Murrieta Heights", 1137.404f, -1358.654f, 34.322f),
            new TinkerLocation("Elysian Island", -57.208f, -2658.793f, 5.737f),
            new TinkerLocation("Tataviam Mountains", 1905.017f, 565.222f, 175.558f),
            new TinkerLocation("La Mesa (Fridgit)", 974.484f, -1718.798f, 30.296f),
            new TinkerLocation("Terminal", 779.077f, -3266.297f, 5.719f),
            new TinkerLocation("La Puerta", -587.728f, -1637.208f, 19.611f),
            new TinkerLocation("La Mesa (Popular St)", 733.99f, -736.803f, 26.165f),
            new TinkerLocation("Del Perro", -1694.632f, -454.082f, 40.712f),
            new TinkerLocation("Magellan Ave", -1330.726f, -1163.948f, 4.313f),
            new TinkerLocation("West Vinewood", -496.618f, 40.231f, 52.316f),
            new TinkerLocation("Downtown Vinewood", 275.527f, 66.509f, 94.108f),
            new TinkerLocation("Pillbox Hill", 260.928f, -763.35f, 30.559f),
            new TinkerLocation("Little Seoul", -478.025f, -741.45f, 30.299f),
            new TinkerLocation("Alamo Sea", 894.94f, 3603.911f, 32.56f),
            new TinkerLocation("North Chumash", -2166.511f, 4289.503f, 48.733f),
            new TinkerLocation("Mount Chiliad", 1465.633f, 6553.67f, 13.771f),
            new TinkerLocation("Mirror Park", 1101.032f, -335.172f, 66.944f),
            new TinkerLocation("Davis", 149.683f, -1655.674f, 29.028f)
        };

                public static readonly TinkerWeapon[] GunVanWeapons =
        {
            new TinkerWeapon(0, "(none)"),
            new TinkerWeapon(-1357824103, "Advanced Rifle"),
            new TinkerWeapon(-1834847097, "Antique Cavalry Dagger"),
            new TinkerWeapon(584646201, "AP Pistol"),
            new TinkerWeapon(961495388, "Assault Rifle Mk II"),
            new TinkerWeapon(-1074790547, "Assault Rifle"),
            new TinkerWeapon(-494615257, "Assault Shotgun"),
            new TinkerWeapon(-270015777, "Assault SMG"),
            new TinkerWeapon(-1786099057, "Baseball Bat"),
            new TinkerWeapon(-853065399, "Battle Axe"),
            new TinkerWeapon(1924557585, "Battle Rifle"),
            new TinkerWeapon(-102323637, "Bottle"),
            new TinkerWeapon(-2066285827, "Bullpup Rifle Mk II"),
            new TinkerWeapon(2132975508, "Bullpup Rifle"),
            new TinkerWeapon(-1654528753, "Bullpup Shotgun"),
            new TinkerWeapon(1703483498, "Candy Cane"),
            new TinkerWeapon(-86904375, "Carbine Rifle Mk II"),
            new TinkerWeapon(-2084633992, "Carbine Rifle"),
            new TinkerWeapon(727643628, "Ceramic Pistol"),
            new TinkerWeapon(-608341376, "Combat MG Mk II"),
            new TinkerWeapon(2144741730, "Combat MG"),
            new TinkerWeapon(171789620, "Combat PDW"),
            new TinkerWeapon(1593441988, "Combat Pistol"),
            new TinkerWeapon(94989220, "Combat Shotgun"),
            new TinkerWeapon(-618237638, "Compact EMP Launcher"),
            new TinkerWeapon(125959754, "Compact Grenade Launcher"),
            new TinkerWeapon(1649403952, "Compact Rifle"),
            new TinkerWeapon(-2067956739, "Crowbar"),
            new TinkerWeapon(-275439685, "Double Barrel Shotgun"),
            new TinkerWeapon(-1746263880, "Double-Action Revolver"),
            new TinkerWeapon(-1916886713, "El Strickler"),
            new TinkerWeapon(2138347493, "Firework Launcher"),
            new TinkerWeapon(1198879012, "Flare Gun"),
            new TinkerWeapon(-1951375401, "Flashlight"),
            new TinkerWeapon(-1568386805, "Grenade Launcher"),
            new TinkerWeapon(1627465347, "Gusenberg Sweeper"),
            new TinkerWeapon(1317494643, "Hammer"),
            new TinkerWeapon(-102973651, "Hatchet"),
            new TinkerWeapon(-771403250, "Heavy Pistol"),
            new TinkerWeapon(-879347409, "Heavy Revolver Mk II"),
            new TinkerWeapon(-1045183535, "Heavy Revolver"),
            new TinkerWeapon(-947031628, "Heavy Rifle"),
            new TinkerWeapon(984333226, "Heavy Shotgun"),
            new TinkerWeapon(177293209, "Heavy Sniper Mk II"),
            new TinkerWeapon(205991906, "Heavy Sniper"),
            new TinkerWeapon(1672152130, "Homing Launcher"),
            new TinkerWeapon(-1716189206, "Knife"),
            new TinkerWeapon(-656458692, "Knuckle Duster"),
            new TinkerWeapon(-581044007, "Machete"),
            new TinkerWeapon(-619010992, "Machine Pistol"),
            new TinkerWeapon(-598887786, "Marksman Pistol"),
            new TinkerWeapon(1785463520, "Marksman Rifle Mk II"),
            new TinkerWeapon(-952879014, "Marksman Rifle"),
            new TinkerWeapon(-1660422300, "MG"),
            new TinkerWeapon(324215364, "Micro SMG"),
            new TinkerWeapon(-1658906650, "Military Rifle"),
            new TinkerWeapon(-1121678507, "Mini SMG"),
            new TinkerWeapon(1119849093, "Minigun"),
            new TinkerWeapon(-1466123874, "Musket"),
            new TinkerWeapon(-1853920116, "Navy Revolver"),
            new TinkerWeapon(1737195953, "Nightstick"),
            new TinkerWeapon(1470379660, "Perico Pistol"),
            new TinkerWeapon(419712736, "Pipe Wrench"),
            new TinkerWeapon(-1716589765, "Pistol .50"),
            new TinkerWeapon(-1075685676, "Pistol Mk II"),
            new TinkerWeapon(453432689, "Pistol"),
            new TinkerWeapon(-1810795771, "Pool Cue"),
            new TinkerWeapon(1853742572, "Precision Rifle"),
            new TinkerWeapon(1432025498, "Pump Shotgun Mk II"),
            new TinkerWeapon(487013001, "Pump Shotgun"),
            new TinkerWeapon(-22923932, "Railgun"),
            new TinkerWeapon(-1312131151, "RPG"),
            new TinkerWeapon(2017895192, "Sawed-Off Shotgun"),
            new TinkerWeapon(-774507221, "Service Carbine"),
            new TinkerWeapon(2024373456, "SMG Mk II"),
            new TinkerWeapon(736523883, "SMG"),
            new TinkerWeapon(100416529, "Sniper Rifle"),
            new TinkerWeapon(62870901, "Snowball Launcher"),
            new TinkerWeapon(-2009644972, "SNS Pistol Mk II"),
            new TinkerWeapon(-1076751822, "SNS Pistol"),
            new TinkerWeapon(-1768145561, "Special Carbine Mk II"),
            new TinkerWeapon(-1063057011, "Special Carbine"),
            new TinkerWeapon(1171102963, "Stun Gun"),
            new TinkerWeapon(317205821, "Sweeper Shotgun"),
            new TinkerWeapon(-538741184, "Switchblade"),
            new TinkerWeapon(350597077, "Tactical SMG"),
            new TinkerWeapon(-624951259, "The Shocker"),
            new TinkerWeapon(1198256469, "Unholy Hellbringer"),
            new TinkerWeapon(-1355376991, "Up-n-Atomizer"),
            new TinkerWeapon(137902532, "Vintage Pistol"),
            new TinkerWeapon(-1238556825, "Widowmaker")
        };

                public static readonly TinkerWeapon[] GunVanThrowables =
        {
            new TinkerWeapon(0, "(none)"),
            new TinkerWeapon(-1813897027, "Grenade"),
            new TinkerWeapon(-37975472, "Tear Gas"),
            new TinkerWeapon(741814745, "Sticky Bomb"),
            new TinkerWeapon(-1420407917, "Proximity Mine"),
            new TinkerWeapon(-1169823560, "Pipe Bomb"),
            new TinkerWeapon(883325847, "Jerry Can"),
            new TinkerWeapon(615608432, "Molotov")
        };
    }
}
