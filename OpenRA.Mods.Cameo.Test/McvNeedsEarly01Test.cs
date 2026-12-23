#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>MCV-NEEDS-EARLY-01 (row mcv_needs_early_01): the building the wanted MCV still misses is tried ahead of the tech turn and holds nothing when it is refused.</summary>
	[TestFixture]
	public sealed class McvNeedsEarly01Test
	{
		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Glue() => Source(Logic + "BaseBuilderQueueManagerCA.McvNeedsEarly01.cs");

		sealed class Probe : IBaseBuildFeasibility
		{
			public string Blocked;
			public string NeedsPower;
			public string ClaimRefused;
			public readonly List<string> Asked = new();

			public bool StageAdmits(BaseBuildCandidate c) => true;

			public bool Feasible(BaseBuildCandidate c, out string admitted)
			{
				Asked.Add(c.Name);
				admitted = c.Name == NeedsPower ? "plant" : c.Name;
				return c.Name != Blocked;
			}

			public bool TryClaim(BaseBuildCandidate c, string admitted) => c.Name != ClaimRefused;
		}

		static BaseBuildSnapshot Snapshot(string need) => new()
		{
			Bank = 1,
			McvNeed = need,
			TechOffers = new List<TechOffer> { new("radar", -1, false), new("helipad", -1, false) },
			StageSource = stage => stage == BaseBuildStage.S2ExpansionRefinery ? new[] { "depot", "refinery" } : null,
		};

		static BaseBuildPick Pick(BaseBuildSnapshot s, Probe probe) => BaseBuildPlanCA.Plan(s, probe, new MersenneTwister(1));

		[Test]
		public void TheMissingPrerequisiteGoesAheadOfTheTechTurn()
		{
			Assert.That(Pick(Snapshot("depot"), new Probe()), Is.EqualTo(new BaseBuildPick("depot", BaseBuildStage.S2ExpansionRefinery, "depot", 1)));
			Assert.That(Pick(Snapshot(null), new Probe()).Name, Is.EqualTo("radar"), "no need = the tech turn first, as before");
		}

		[Test]
		public void ItsPowerPlantIsStartedForItAsForAnyOtherCandidate()
		{
			Assert.That(Pick(Snapshot("depot"), new Probe { NeedsPower = "depot" }),
				Is.EqualTo(new BaseBuildPick("plant", BaseBuildStage.S2ExpansionRefinery, "depot", 1)));
		}

		[Test]
		public void ARefusalHoldsNothingAndIsNotTestedTwice()
		{
			var probe = new Probe { Blocked = "depot" };
			Assert.That(Pick(Snapshot("depot"), probe).Name, Is.EqualTo("radar"), "the tech turn follows on the same visit");
			Assert.That(Pick(Snapshot("depot"), new Probe { ClaimRefused = "depot" }).Name, Is.EqualTo("radar"));

			var s = Snapshot("depot");
			s.TechOffers = null;
			probe = new Probe { Blocked = "depot" };
			Assert.That(Pick(s, probe).Name, Is.EqualTo("refinery"));
			Assert.That(probe.Asked, Is.EqualTo(new[] { "depot", "refinery" }), "S2 offers it again and skips the second test");
		}

		[Test]
		public void TheOpeningTheDelayAndADueRefineryComeFirst()
		{
			var glue = Glue();
			Assert.That(glue, Does.Contain("if (s.DefenceQueue || s.OpeningActive || !McvNeedsEarlyOn)"));
			Assert.That(glue, Does.Contain("BuildingDelayRunning(want) || NoSpaceBanned(want) || PlannerTypeInFlight(want) || RefineryFirstStalePrerequisite(want)"));
			Assert.That(glue, Does.Contain("if (baseBuilder.YardWantsFirstRefinery() || TechRef2Due(buildable, false))"));

			var tech = Source(Logic + "BaseBuilderQueueManagerCA.TechBuild01.cs");
			var gate = tech.IndexOf("if (s.TechHold == null)", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0));
			Assert.That(tech.IndexOf("s.McvNeed = mcvNeed;", StringComparison.Ordinal), Is.GreaterThan(gate), "only behind the gate of the tech turn");
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedOnce()
		{
			Assert.That(Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs"), Does.Contain("public readonly bool McvNeedsEarly = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), "\n\t\tMcvNeedsEarly: true\n").Count, Is.EqualTo(1));
			Assert.That(AblationIds.McvNeedsEarly01, Is.EqualTo("mcv_needs_early_01"));
		}

		// Sol's case: two refineries stand on field A and a third is on the way, so the older count says nothing is due, while the reached field B has none.
		[Test]
		public void AReachedFieldWithoutARefineryGoesFirst()
		{
			Assert.That(RefineryFirstCA.Due(1, 2, 1), Is.False, "the older count does not see field B");

			var s = Snapshot("depot");
			s.McvNeedAhead = "refinery";
			Assert.That(Pick(s, new Probe()), Is.EqualTo(new BaseBuildPick("refinery", BaseBuildStage.S2ExpansionRefinery, "refinery", 1)));

			// One rule and one pick for S2 and for the early slot; it reads the claim of this queue next to the older count.
			var rule = Source(Logic + "BaseBuilderQueueManagerCA.RefFirstService01.cs");
			Assert.That(rule, Does.Contain("var firstService = firstServiceClaim.HasValue && !s.OpeningActive;\n\t\t\tdue = RefineryFirstDueNow || firstService;"));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01Stages.cs"), Does.Contain("var dueRefinery = RefineryAheadOfPrerequisite(queue, buildable, power, snapshot, out var refineryFirst);"));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.TechBuild01.cs"), Does.Contain("if (mcvNeed != null && RefineryAheadOfPrerequisite(queue, buildable, power, s, out _) is { } ahead)"));
		}

		[Test]
		public void ARefineryThatCannotStartLetsThePrerequisiteGo()
		{
			var s = Snapshot("depot");
			s.McvNeedAhead = "refinery";
			var probe = new Probe { Blocked = "refinery" };
			Assert.That(Pick(s, probe), Is.EqualTo(new BaseBuildPick("depot", BaseBuildStage.S2ExpansionRefinery, "depot", 2)), "cannot start: the depot on the same visit");
			Assert.That(probe.Asked, Is.EqualTo(new[] { "refinery", "depot" }));
			Assert.That(Pick(s, new Probe { ClaimRefused = "refinery" }).Name, Is.EqualTo("depot"));
		}

		// The pause after the saving time ends only the limit on other starts. The offer never reads it: a refinery that can start keeps the first place, one that still fails lets the depot go.
		[Test]
		public void TheSavingPauseDoesNotTakeTheRefineryItsPlace()
		{
			var until = 850 + RefFirstServiceCA.RetryTicks(FirstServiceReleaseReason.SavingDeadline);
			Assert.That(RefFirstServiceCA.CanRetry(until, 851), Is.False, "paused at the next visit");

			var s = Snapshot("depot");
			s.McvNeedAhead = "refinery";
			Assert.That(Pick(s, new Probe()).Name, Is.EqualTo("refinery"), "paused, affordable now");
			Assert.That(Pick(s, new Probe { Blocked = "refinery" }).Name, Is.EqualTo("depot"), "paused, still too dear");

			var rule = Source(Logic + "BaseBuilderQueueManagerCA.RefFirstService01.cs");
			var from = rule.IndexOf("ActorInfo RefineryAheadOfPrerequisite(", StringComparison.Ordinal);
			var body = rule[from..rule.IndexOf("RefineryAnchorClaim? RefFirstServiceForStart(", from, StringComparison.Ordinal)];
			Assert.That(body, Does.Not.Contain("Paused"));
			Assert.That(Glue(), Does.Not.Contain("Paused"));
		}

		// Short of power, S2 offers the plant in the place of the refinery. Refused, it stays open for the power stage, which is not under the limit on other starts.
		[Test]
		public void ThePlantTheRefineryNeedsKeepsItsPlace()
		{
			var s = Snapshot("depot");
			s.McvNeedAhead = "plant";
			s.McvNeedAheadIsPlant = true;
			Assert.That(Pick(s, new Probe()).Name, Is.EqualTo("plant"));
			Assert.That(Pick(s, new Probe { Blocked = "plant" }).Name, Is.EqualTo("depot"));

			s.TechOffers = null;
			s.StageSource = stage => stage == BaseBuildStage.S2ExpansionRefinery ? new[] { "plant" } : null;
			var probe = new Probe { Blocked = "plant", ClaimRefused = "depot" };
			Pick(s, probe);
			Assert.That(probe.Asked, Is.EqualTo(new[] { "plant", "depot", "plant" }), "not marked as failed");
		}

		// One answer per queue visit: no second pick and no second log row when the walk reaches S2.
		[Test]
		public void TheSharedRuleIsAskedOncePerVisit()
		{
			var rule = Source(Logic + "BaseBuilderQueueManagerCA.RefFirstService01.cs");
			Assert.That(rule, Does.Contain("firstServiceClaim = null;\n\t\t\trefineryAhead = null;"), "cleared at the start of every visit, also with the row off");
			Assert.That(rule, Does.Contain("if (refineryAhead is { } known)\n\t\t\t{\n\t\t\t\tdue = known.Due;\n\t\t\t\treturn known.Offer;"));
		}

		[Test]
		public void WithoutAWantedPrerequisiteTheTechTurnKeepsItsPlace()
		{
			var s = Snapshot(null);
			s.McvNeedAhead = "refinery";
			Assert.That(Pick(s, new Probe()).Name, Is.EqualTo("radar"));
		}

		// The start of a waiting MCV or harvester behind one running unit: CheapestFree takes only a queue with a slot above 0, so the top-up queue is entered as 1.
		[Test]
		public void AWaitingRequestCanPickATopUpQueue()
		{
			Assert.That(Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs"), Does.Contain("free.Add(Math.Max(1, PaygoFreeSlots(queue)));"));
			Assert.That(McvPaygoCA.CheapestFree(new[] { 1 }, new[] { 3000 }), Is.EqualTo(0));
		}
	}
}
