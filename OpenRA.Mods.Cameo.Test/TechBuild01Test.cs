#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class TechBuild01Test
	{
		sealed class Manager : OpenRA.Traits.IDisabledTrait
		{
			public bool IsTraitDisabled { get; set; }
		}

		[Test]
		public void TechGuardFollowsEnabledManagerAndCanBeAbsent()
		{
			var managers = new[] { new Manager { IsTraitDisabled = true }, new Manager { IsTraitDisabled = true }, new Manager() };
			Assert.That(BaseBuilderBotModuleCA.ActiveTechGuard(managers), Is.SameAs(managers[2]));
			managers[2].IsTraitDisabled = true;
			Assert.That(BaseBuilderBotModuleCA.ActiveTechGuard(managers), Is.Null);
			managers[1].IsTraitDisabled = false;
			Assert.That(BaseBuilderBotModuleCA.ActiveTechGuard(managers), Is.SameAs(managers[1]));
			Assert.That(BaseBuilderBotModuleCA.ActiveTechGuard(System.Array.Empty<Manager>()), Is.Null);
		}

		sealed class Probe : IBaseBuildFeasibility
		{
			public string CashBlocked;
			public string NoSpace;
			public string Refused;
			public string NeedsPower;
			public bool Ref2Due;
			public bool StageAdmits(BaseBuildCandidate c) => true;
			public bool Feasible(BaseBuildCandidate c, out string admitted)
			{
				admitted = c.Name == NeedsPower ? "plant" : c.Name;
				return c.Name != NoSpace && c.Name != CashBlocked && !Ref2First.HoldsRadar(Ref2Due, c.Name == "radar", "steamroller");
			}

			public bool TryClaim(BaseBuildCandidate c, string admitted) => c.Name != Refused;
		}

		static BaseBuildSnapshot Snapshot() => new()
		{
			Bank = 1,
			TechOffers = new List<TechOffer> { new("tier", -1, false) },
			StageSource = stage => stage == BaseBuildStage.S2ExpansionRefinery ? new[] { "repeat" } : null,
		};

		static BaseBuildPick Pick(BaseBuildSnapshot s, Probe probe) =>
			BaseBuildPlanCA.Plan(s, probe, new MersenneTwister(1));

		[TestCase(true, true, true, false, 1, null)]
		[TestCase(false, true, true, false, 50, "foundation")]
		[TestCase(true, false, true, false, 50, "foundation")]
		[TestCase(true, true, false, false, 50, "power")]
		[TestCase(true, true, true, true, 50, "core_attack")]
		[TestCase(true, true, true, false, 0, "cash")]
		public void Gate(bool refinery, bool production, bool power, bool alarm, int bank, string reason) =>
			Assert.That(BaseBuilderQueueManagerCA.TechGate(refinery, production, power, alarm, bank), Is.EqualTo(reason));

		[Test]
		public void FirstProviderBeatsExpansionAndKeepsPowerSubstitution()
		{
			var s = Snapshot();
			Assert.That(Pick(s, new Probe()).Name, Is.EqualTo("tier"));
			Assert.That(Pick(s, new Probe { NeedsPower = "tier" }),
				Is.EqualTo(new BaseBuildPick("plant", BaseBuildStage.S5CoreOnce, "tier", 1)));
			Assert.That(Pick(s, new Probe { CashBlocked = "tier" }).Name, Is.EqualTo("repeat"));
			Assert.That(Pick(s, new Probe { Refused = "tier" }).Name, Is.EqualTo("repeat"));
		}

		[Test]
		public void RadarWaitsForSecondRefineryThenWinsNextTurn()
		{
			var s = Snapshot();
			s.TechOffers[0] = new TechOffer("radar", -1, false);
			s.StageSource = stage => stage == BaseBuildStage.S2ExpansionRefinery ? new[] { "refinery" } : null;
			var probe = new Probe { Ref2Due = true };
			Assert.That(Pick(s, probe).Name, Is.EqualTo("refinery"));
			probe.Ref2Due = false;
			Assert.That(Pick(s, probe).Name, Is.EqualTo("radar"));
		}

		[Test]
		public void FirstProviderPreemptsOpeningAndProductionRepeats()
		{
			var s = Snapshot();
			s.TierLine = 1;
			s.OpeningActive = true;
			s.OpeningOrder = [new(OpeningRole.WarFactory, 2)];
			s.OpeningStatus = _ => ("repeat", 1);
			s.StageSource = stage => stage == BaseBuildStage.S8ProductionCycle ? new[] { "repeat" } : null;
			Assert.That(Pick(s, new Probe()).Name, Is.EqualTo("tier"));
			s.OpeningActive = false;
			Assert.That(Pick(s, new Probe()).Name, Is.EqualTo("tier"));
		}

		[Test]
		public void SplitDefenceQueueCanBuildStrategicProvider()
		{
			var s = Snapshot();
			s.DefenceQueue = s.QueueSplit = true;
			s.TechOffers.Add(new TechOffer("strategic", -1, true));
			Assert.That(Pick(s, new Probe { CashBlocked = "tier" }).Name, Is.EqualTo("strategic"));
			Assert.That(TechBuildIndex.Limit(true, int.MaxValue), Is.EqualTo(1));
			Assert.That(TechBuildIndex.Limit(true, 2), Is.EqualTo(2));
			Assert.That(TechBuildIndex.Limit(false, int.MaxValue), Is.EqualTo(int.MaxValue));
		}

		[Test]
		public void TwoTechRefusalsLeaveTheNormalLadderOpen()
		{
			var s = Snapshot();
			s.TechOffers.Add(new TechOffer("second", -1, false));
			s.TechOffers.Add(new TechOffer("third", -1, false));
			var pick = Pick(s, new Probe { NoSpace = "tier", Refused = "second" });
			Assert.That(s.TechTests, Is.EqualTo(2));
			Assert.That(pick.Name, Is.EqualTo("repeat"));
			Assert.That(pick.Tests, Is.EqualTo(3));
		}

		[Test]
		public void PermanentlyUnplaceableDefenceDoesNotStarveSuperweapon()
		{
			var s = Snapshot();
			s.DefenceQueue = s.QueueSplit = true;
			s.TechOffers[0] = new TechOffer("super", -1, true);
			s.TechDefences = new List<string> { "tower" };
			Assert.That(Pick(s, new Probe()).Name, Is.EqualTo("tower"));
			var probe = new Probe { NoSpace = "tower" };
			for (var i = 0; i < 3; i++)
				Assert.That(Pick(s, probe).Name, Is.EqualTo("super"));
			Assert.That(Pick(s, new Probe { Refused = "tower" }).Name, Is.EqualTo("super"));
			s.TechDefences.Clear();
			Assert.That(Pick(s, new Probe()).Name, Is.EqualTo("super"));
		}

		[Test]
		public void RefusedFirstCopyYieldsToUntestedProvider()
		{
			var s = Snapshot();
			s.TechOffers.Add(new TechOffer("other", -1, true));
			s.TechOffers.Sort();
			Assert.That(s.TechOffers[0].Name, Is.EqualTo("tier"));
			s.TechOffers[0] = new TechOffer("tier", 50, false);
			s.TechOffers.Sort();
			Assert.That(s.TechOffers[0].Name, Is.EqualTo("other"));
		}
	}
}
