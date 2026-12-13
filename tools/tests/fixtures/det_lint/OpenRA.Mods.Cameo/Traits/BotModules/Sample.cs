using System;
using System.Collections.Generic;
using System.Linq;

namespace Fixture
{
	class Sample
	{
		static int counter;
		static readonly Dictionary<string, int> cache = new();
		static readonly string Name = "fixture";
		static bool Enabled => counter > 0;

		readonly int players;

		public Sample(World world)
		{
			players = world.Players.Count();
		}

		public void Tick(World world)
		{
			var started = Stopwatch.GetTimestamp();
			var ratio = 0.5;
			var best = world.Players.OrderBy(p => p.Score).First();
			var seed = name.GetHashCode();
			var cardKey = $"{started}:{seed.GetHashCode()}";
			var stamp = $"{DateTime.Now}";
		}

#if CAMEO_DEV_LOGGING
		void Dump()
		{
			var t = Stopwatch.GetTimestamp();
			var f = 1.5;
		}
#endif
	}
}
