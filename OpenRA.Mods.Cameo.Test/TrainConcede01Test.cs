// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class TrainConcede01Test
	{
		[TestCase(true, true, true, 1, true, 2, false, true)]
		[TestCase(false, true, true, 1, true, 2, false, false)]
		[TestCase(true, false, true, 1, true, 2, false, false)]
		[TestCase(true, true, false, 1, true, 2, false, false)]
		[TestCase(true, true, true, 2, true, 2, false, false)]
		[TestCase(true, true, true, 1, false, 2, false, false)]
		[TestCase(true, true, true, 1, true, 1, false, false)]
		[TestCase(true, true, true, 1, true, 2, true, false)]
		public void Admission(bool headless, bool host, bool fresh, int clients, bool referee, int count, bool human, bool allowed) =>
			Assert.That(TrainConcedeGate.Allow(headless, host, fresh, clients, referee, count, human), Is.EqualTo(allowed));

		[Test]
		public void OnlyARequestedLossGetsConcessionMetadata()
		{
			Assert.That(TrainConcedeGate.Record(true, false), Is.False);
			Assert.That(TrainConcedeGate.Record(false, true), Is.False);
			Assert.That(TrainConcedeGate.Record(true, true), Is.True);
			var detail = TrainConcedeGate.Describe(2, 1, new TrainConcedeGate.Request(1700, 200));
			Assert.That((detail.seat, detail.team, detail.tick, detail.since, detail.reason),
				Is.EqualTo((2, 1, 1700, 200, "team_no_yard_mcv_production_refinery_weaker")));
		}

		[Test]
		public void RecoveryTypesComeFromEveryMcvManager()
		{
			static McvExpansionManagerBotModuleInfo Info(string yaml) =>
				FieldLoader.Load<McvExpansionManagerBotModuleInfo>(new MiniYaml("", MiniYaml.FromString(yaml, "test")));

			var mod = Info("McvTypes: mcv\nConstructionYardTypes: fact\nMcvFactoryTypes: weap\n");
			var pack = Info("McvTypes: usmcv\nConstructionMcvTypes: dozer\nConstructionYardTypes: uscmd\n");
			var types = new HashSet<string>();
			Assert.That(TrainConcedeGate.Recovery(new[] { mod, pack }, types), Is.True);
			Assert.That(types, Is.EquivalentTo(new[] { "mcv", "fact", "weap", "usmcv", "dozer", "uscmd" }));
			Assert.That(TrainConcedeGate.Recovery(new[] { Info("McvTypes: mcv\n") }, new HashSet<string>()), Is.False);
			Assert.That(TrainConcedeGate.Recovery([], new HashSet<string>()), Is.False);
		}

		[TestCase(10, 10, false)]
		[TestCase(11, 10, false)]
		[TestCase(9, 10, true)]
		public void StrictDeficit(long own, long enemy, bool expected) =>
			Assert.That(TrainConcedeGate.Losing(own, enemy), Is.EqualTo(expected));

		[TestCase(1510, 10, true, true, true)]
		[TestCase(1509, 10, true, true, false)]
		[TestCase(1510, 1500, true, true, false)]
		[TestCase(1510, 10, false, true, false)]
		[TestCase(1510, 10, true, false, false)]
		public void TeamGate(int now, int since, bool allies, bool enemy, bool due) =>
			Assert.That(TrainConcedeGate.Due(now, since, allies, enemy), Is.EqualTo(due));
	}
}
#endif
