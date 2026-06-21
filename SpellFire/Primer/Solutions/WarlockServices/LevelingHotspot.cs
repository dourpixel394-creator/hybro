using System.Collections.Generic;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	internal sealed class LevelingHotspot
	{
		public string Name { get; }
		public int MapId { get; }
		public int MinLevel { get; }
		public int MaxLevel { get; }
		public Vector3 Position { get; }

		public LevelingHotspot(string name, int mapId, int minLevel, int maxLevel, Vector3 position)
		{
			Name = name;
			MapId = mapId;
			MinLevel = minLevel;
			MaxLevel = maxLevel;
			Position = position;
		}
	}

	internal static class LevelingHotspotCatalog
	{
		public static readonly List<LevelingHotspot> DefaultHotspots = new List<LevelingHotspot>
		{
			new LevelingHotspot("Northshire/Goldshire", 0, 1, 10, new Vector3(-9460f, 56f, 56f)),
			new LevelingHotspot("Westfall Sentinel Hill", 0, 10, 20, new Vector3(-10628f, 1035f, 34f)),
			new LevelingHotspot("Lakeshire", 0, 15, 25, new Vector3(-9275f, -2287f, 68f)),
			new LevelingHotspot("Darkshire", 0, 20, 30, new Vector3(-10531f, -1162f, 28f)),
			new LevelingHotspot("Stranglethorn Rebel Camp", 0, 30, 45, new Vector3(-11317f, -203f, 76f)),
			new LevelingHotspot("Western Plaguelands", 0, 50, 58, new Vector3(1719f, -1604f, 60f)),
			new LevelingHotspot("Light's Hope Chapel", 0, 53, 60, new Vector3(2274f, -5320f, 88f)),
			new LevelingHotspot("Valley of Trials/Sen'jin", 1, 1, 10, new Vector3(-618f, -4251f, 39f)),
			new LevelingHotspot("Crossroads", 1, 10, 25, new Vector3(-441f, -2649f, 96f)),
			new LevelingHotspot("Stonetalon Sun Rock", 1, 18, 30, new Vector3(938f, 1040f, 104f)),
			new LevelingHotspot("Shimmering Flats", 1, 25, 35, new Vector3(-6230f, -3869f, -58f)),
			new LevelingHotspot("Gadgetzan", 1, 40, 50, new Vector3(-7142f, -3813f, 9f)),
			new LevelingHotspot("Marshal's Refuge", 1, 48, 55, new Vector3(-6189f, -1099f, -214f)),
			new LevelingHotspot("Thrallmar/Honor Hold", 530, 58, 63, new Vector3(228f, 2662f, 87f)),
			new LevelingHotspot("Zangarmarsh Cenarion", 530, 60, 64, new Vector3(263f, 7818f, 22f)),
			new LevelingHotspot("Shattrath outskirts", 530, 62, 65, new Vector3(-1878f, 5422f, -13f)),
			new LevelingHotspot("Nagrand Garadar/Telaar", 530, 64, 67, new Vector3(-1516f, 7145f, 57f)),
			new LevelingHotspot("Netherstorm Area 52", 530, 67, 70, new Vector3(3049f, 3688f, 143f)),
			new LevelingHotspot("Borean start", 571, 68, 72, new Vector3(2918f, 6244f, 208f)),
			new LevelingHotspot("Howling Fjord camp", 571, 68, 72, new Vector3(1100f, -5097f, 9f)),
			new LevelingHotspot("Dragonblight", 571, 71, 75, new Vector3(3511f, 274f, 46f)),
			new LevelingHotspot("Zul'Drak", 571, 74, 77, new Vector3(5560f, -3211f, 371f)),
			new LevelingHotspot("Sholazar", 571, 76, 80, new Vector3(5578f, 5812f, -69f)),
			new LevelingHotspot("Storm Peaks", 571, 77, 80, new Vector3(6186f, -1058f, 410f)),
			new LevelingHotspot("Icecrown", 571, 77, 80, new Vector3(7464f, -738f, 791f)),
		};
	}
}
