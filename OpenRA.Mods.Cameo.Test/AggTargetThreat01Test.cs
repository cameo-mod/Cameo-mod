using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class AggTargetThreat01Test
	{
		sealed class Threat : IBotRegionThreatProvider
		{
			readonly int value;
			public Threat(int value) { this.value = value; }
			public int RememberedEnemyThreatAt(CPos cell) => value;
		}

		sealed class Disabled : IBotRegionThreatProvider, IDisabledTrait
		{
			public bool IsTraitDisabled => true;
			public int RememberedEnemyThreatAt(CPos cell) => 99999;
		}

		[Test]
		public void ArrayMergeMatchesEnumerableAndIgnoresDisabled()
		{
			IBotRegionThreatProvider[] missing = null;
			Assert.That(missing.MergedThreatAt(default), Is.Zero);
			var providers = new IBotRegionThreatProvider[] { null, new Threat(200), new Disabled(), new Threat(600) };
			Assert.That(providers.MergedThreatAt(default), Is.EqualTo(((IEnumerable<IBotRegionThreatProvider>)providers).MergedThreatAt(default)).And.EqualTo(600));
		}

		[Test]
		public void DefenceExcludesOwnAndRetainsSeenFloor()
		{
			Assert.That(AggTargetThreatPolicy.Select(false, 40, 1000, 1000), Is.EqualTo(40));
			Assert.That(AggTargetThreatPolicy.Select(true, 0, 1000, 1000), Is.Zero);
			Assert.That(AggTargetThreatPolicy.Select(true, 40, 500, 1000), Is.EqualTo(40));
			Assert.That(AggTargetThreatPolicy.Select(true, 0, 2000, 1000), Is.EqualTo(1000));
			Assert.That(AggTargetThreatPolicy.Select(true, 0, 1000, 0), Is.EqualTo(1000));
			var garrison = BotFogMemory.ObservedValue(0, true, 4, 250);
			Assert.That(garrison, Is.EqualTo(1000));
			Assert.That(AggTargetThreatPolicy.Select(true, 0, garrison, garrison), Is.Zero);
		}
	}
}
