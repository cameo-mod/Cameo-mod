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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// REFINERY-FIRST-01 (row refinery_first_01; USER 12-22: a refinery for a reached field before any other building). The rules are tested directly, power and lane on the
	// owner fixture below, the planner side, the arm and the order of the stage by pins.
	[TestFixture]
	public sealed class RefineryFirst01Test
	{
		const string Ca = "mods/CA/Traits/BotModules/";
		const string Logic = Ca + "BotModuleLogic/";
		const string Planner = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void ARefineryIsDueWhileMoreReachedFieldsWaitThanRefineriesAreOnTheWay()
		{
			Assert.That(RefineryFirstCA.Due(1, 1, 0), Is.True);
			Assert.That(RefineryFirstCA.Due(1, 1, 1), Is.False, "one is on the way");
			Assert.That(RefineryFirstCA.Due(2, 1, 1), Is.True, "two fields wait");
			Assert.That(RefineryFirstCA.Due(0, 3, 0), Is.False);
			Assert.That(RefineryFirstCA.Due(2, 0, 0), Is.False, "the first refinery keeps its place in the opening (barracks first)");
		}

		[Test]
		public void ItOutranksTheIntervalAndTheFirstCopiesButNotTheFirstWarFactory()
		{
			Assert.That(RefineryFirstCA.OutranksEconomy(true, RefineryFieldGateCA.EconomyVerdict.WaitInterval), Is.True);
			Assert.That(RefineryFirstCA.OutranksEconomy(true, RefineryFieldGateCA.EconomyVerdict.YieldEssential), Is.True);
			Assert.That(RefineryFirstCA.OutranksEconomy(true, RefineryFieldGateCA.EconomyVerdict.WaitFactory), Is.False);
			Assert.That(RefineryFirstCA.OutranksEconomy(false, RefineryFieldGateCA.EconomyVerdict.WaitInterval), Is.False);
		}

		[Test]
		public void ADroppedRefineryDoesNotHandTheLaneToA15000Building()
		{
			// Game g2, t10072: mill dropped, bank 2, a 15,000 gold mine took the only lane for 4,068 ticks.
			Assert.That(RefineryFirstCA.LaneGuard(true, 0, 15000, 2, 2000), Is.True);
			Assert.That(RefineryFirstCA.LaneGuard(true, 0, 500, 2, 2000), Is.False, "a small item may still go");
			Assert.That(RefineryFirstCA.LaneGuard(true, 0, 15000, 15000, 2000), Is.False, "the bank covers it");
			Assert.That(RefineryFirstCA.LaneGuard(false, 0, 15000, 2, 2000), Is.False, "no refinery was refused at this visit");
			Assert.That(RefineryFirstCA.LaneGuard(true, RefineryFirstCA.LaneGuardMaxTicks + 1, 15000, 2, 2000), Is.False, "it ends by itself");
		}

		[Test]
		public void TheFirstCallOnCashEndsWhenPaidGoneAttackedOrTooOld()
		{
			Assert.That(RefineryFirstCA.CashHolds(100, 900, false), Is.True);
			Assert.That(RefineryFirstCA.CashHolds(900, 900, false), Is.False, "the bank covers the rest");
			Assert.That(RefineryFirstCA.CashHolds(100, 900, true), Is.False, "never under attack");
			Assert.That(RefineryFirstCA.CashHolds(100, -1, false), Is.False, "not in its queue");

			Assert.That(RefineryFirstCA.CashHoldEnds(10, 900), Is.False);
			Assert.That(RefineryFirstCA.CashHoldEnds(10, 0), Is.True, "paid");
			Assert.That(RefineryFirstCA.CashHoldEnds(10, -1), Is.False, "the order may still be on its way");
			Assert.That(RefineryFirstCA.CashHoldEnds(RefineryFirstCA.OrderShowTicks + 1, -1), Is.True, "gone");
			Assert.That(RefineryFirstCA.CashHoldEnds(RefineryFirstCA.CashHoldMaxTicks + 1, 900), Is.True, "bounded");
		}

		[Test]
		public void AStandingPrerequisiteIsNotBoughtAgain()
		{
			Assert.That(RefineryFirstCA.StalePrerequisite("smith", "smith", null, null, true), Is.True);
			Assert.That(RefineryFirstCA.StalePrerequisite("smith", "smith", null, null, false), Is.False, "still missing");
			Assert.That(RefineryFirstCA.StalePrerequisite("smith", "smith", "smith", null, true), Is.False, "also wanted as a crawl link");
			Assert.That(RefineryFirstCA.StalePrerequisite("tower", "smith", null, "tower", true), Is.False, "another want");
			Assert.That(RefineryFirstCA.StalePrerequisite(null, null, null, null, true), Is.False);
		}

		[Test]
		public void TheDropCauseNamesSpaceDelayOrPower()
		{
			Assert.That(RefineryFirstCA.DropCause("a5_power"), Is.EqualTo("power"));
			Assert.That(RefineryFirstCA.DropCause("a5_relief_basic"), Is.EqualTo("power"));
			Assert.That(RefineryFirstCA.DropCause("no_space"), Is.EqualTo("no_space"));
			Assert.That(RefineryFirstCA.DropCause("delay"), Is.EqualTo("delay"));
			Assert.That(RefineryFirstCA.DropCause(null), Is.EqualTo("unknown"));

			var pipeline = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("NoteFailedTest(name, \"no_space\");\n\t\t\tif (NavalNeedsWater(info) || NoSpaceBanned(name))"));
			Assert.That(pipeline, Does.Contain("NoteFailedTest(name, \"delay\");\n\t\t\treturn !BuildingStillDelayed(name);"));
			Assert.That(Source(Logic + "BaseBuilderQueueManagerCA.ExpYardP1.cs"), Does.Not.Contain("space_delay_or_power"));
		}

		[Test]
		public void TheRefineryIsOfferedBeforeThePrerequisiteAndPowerStaysAhead()
		{
			var stages = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01Stages.cs");
			var stage = stages[stages.IndexOf("IEnumerable<string> PipelineExpansionStage(", StringComparison.Ordinal)..];
			var due = stage.IndexOf("yield return dueRefinery.Name;", StringComparison.Ordinal);
			Assert.That(due, Is.GreaterThan(0));
			Assert.That(stage.IndexOf("if (McvStartOn && law != null)", StringComparison.Ordinal), Is.GreaterThan(due));
			Assert.That(stage.IndexOf("if (refineryFirst)\n\t\t\t{", StringComparison.Ordinal), Is.GreaterThan(due), "not offered twice");
			Assert.That((int)BaseBuildStage.S1Power, Is.LessThan((int)BaseBuildStage.S2ExpansionRefinery), "the power stage stays ahead");

			var pipeline = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			var admit = pipeline[pipeline.IndexOf("bool AdmitPlanned(", StringComparison.Ordinal)..];
			Assert.That(admit.IndexOf("RefineryFirstNoteStart(queue, item);", StringComparison.Ordinal),
				Is.InRange(0, admit.IndexOf("baseBuilder.BuildingsBeingProduced[item.Name] =", StringComparison.Ordinal)), "judged before the start counts as in flight");
			Assert.That(pipeline, Does.Contain("if (RefineryFirstRefuses(info))\n\t\t\t\treturn false;"));

			var unit = Source(Ca + "UnitBuilderBotModuleCA.cs");
			Assert.That(unit, Does.Contain("if (baseBuilder != null && baseBuilder.RefineryFirstCashHold)\n\t\t\t{\n\t\t\t\tNoteProductionGate(\"held_refinery_first\");\n\t\t\t\treturn;"));
			Assert.That(unit, Does.Contain("if (baseBuilder != null && baseBuilder.RefineryFirstCashHold)\n\t\t\t\tpaidQueued++;"));
		}

		[Test]
		public void ThePlannerListsReachedUnservedSafeFieldsAndLeavesTheOrderAlone()
		{
			var glue = Source(Planner + ".RefineryFirst01.cs");
			Assert.That(glue, Does.Contain("FrontierTouchesRefineryZone(buildingTiles, zoneCellsById[zone], Info.ReachCells) && builder.ExpansionRefinerySafe(anchors[i])"));
			Assert.That(glue, Does.Contain("RefineryFirstSameField(a, index) && ZoneStandingCount(anchorFieldIds[a]) > 0"), "two zones of one patch are one field");
			Assert.That(glue, Does.Contain("AnchorBlockedForClaims(index, tick)"), "a parked or reserved field does not count");
			Assert.That(glue, Does.Not.Contain("order.Insert").And.Not.Contain("order.Remove").And.Not.Contain("order.Sort"));
			foreach (var row in new[] { "field_reached", "ref_placed" })
				Assert.That(glue, Does.Contain("\"" + row + "\""), row);

			Assert.That(Source(Ca + "BaseBuilderBotModuleCA.RefineryFirst01.cs"), Does.Contain("\"ref_started\""));
			Assert.That(Source(Planner + ".cs"), Does.Contain("keptClaimOrder.AddRange(order);\n\t\t\tRefineryFirstReplan(order, buildingTiles, tick);"));
			Assert.That(Source(Planner + ".CrawlRefineryFollow.cs"), Does.Contain("field = ResourceFieldIdForAnchor(NearestZone(followed.Center));"), "B4: one numbering in the follow row");
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedInTheYaml()
		{
			Assert.That(AblationIds.RefineryFirst01, Is.EqualTo("refinery_first_01"));
			Assert.That(new BaseBuilderBotModuleCAInfo().RefineryFirst, Is.False, "off in code");
			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, @"\n\t\tRefineryFirst: true\n").Count, Is.EqualTo(1));
			Assert.That(ai.IndexOf("\n\t\tRefineryFirst: true\n", StringComparison.Ordinal),
				Is.InRange(ai.IndexOf("\tBaseBuilderBotModuleCA@generic:", StringComparison.Ordinal), ai.IndexOf("\tBaseBuilderBotModuleCA@classic:", StringComparison.Ordinal)), "Classic unchanged");
		}
	}

	public sealed partial class PowerHardFloorOwner05Test
	{
		sealed class RefineryFirstLaw : IBotExpansionTargetProvider
		{
			public int Fields;
			public CPos? ExpansionTarget => new CPos(3, 3);
			public CPos? RefineryClaimTarget => ExpansionTarget;
			public int ExpansionTargetClaimRadius => 3;
			public bool WantsRefineryAtExpansionTarget => true;
			public bool RefineryLawActive => true;

			public int RefineryFirstFields(out CPos anchor)
			{
				anchor = new CPos(3, 3);
				return Fields;
			}
		}

		// Two reached fields and one refinery on the way: one more is due. Supply above the floor of the standing load, below it with the refinery.
		static Fixture RefineryFirstFixture(int bank, bool on, out RefineryFirstLaw law)
		{
			var f = new Fixture((int)PowerArbiter.HardFloorTarget(1000, 1000, 0) + 1, 1000, bank);
			Mount(f.Owner.Info, nameof(BaseBuilderBotModuleCAInfo.BbPipeline01), true);
			Mount(f.Owner.Info, nameof(BaseBuilderBotModuleCAInfo.RefineryFirst), on);
			f.Grant(true);
			law = new RefineryFirstLaw { Fields = 2 };
			Mount(f.Owner, "expansionTargetProviders", new IBotExpansionTargetProvider[] { law });
			f.Owner.BuildingsBeingProduced[Refinery] = 1;
			return f;
		}

		[Test]
		public void ADueRefineryGetsThePlantTheBankCannotPayAtOnce()
		{
			var f = RefineryFirstFixture(2, true, out var law);
			var refinery = f.Item(Refinery);
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, refinery, null), Is.EqualTo(false), "the floor refuses the refinery");
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, refinery), Is.SameAs(f.Item(Cheap)));
			Assert.That(Invoke(f.Owner, "PowerAllowsPick", f.Build, f.Item(Cheap), refinery), Is.EqualTo(true));
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, f.Item(FirstDraw)), Is.Null, "for the refinery only");

			law.Fields = 1;
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, refinery), Is.Null, "none is due");
		}

		[Test]
		public void WithTheRowOffNothingChangesForAnEmptyBank()
		{
			var f = RefineryFirstFixture(2, false, out _);
			Assert.That(f.Owner.RefineryFirstArmed, Is.False);
			Assert.That(Invoke(f.Owner, "HardFloorPlantForLoad", f.Build, f.Item(Refinery)), Is.Null);
			Assert.That(f.Owner.RefineryFirstCashHold, Is.False);
		}

		[Test]
		public void TheLaneOfARefusedDueRefineryIsClosedToA15000BuildingOnly()
		{
			var f = RefineryFirstFixture(2, true, out var law);
			var manager = f.BuildingManager();
			var mine = new ActorInfo("power-fixture-gold-mine", Configure<ValuedInfo>((nameof(ValuedInfo.Cost), 15000)));
			Assert.That(Invoke(manager, "RefineryFirstRefuses", mine), Is.EqualTo(false), "nothing was refused yet");

			Invoke(manager, "RefineryFirstNoteRefused", Refinery);
			Assert.That(Invoke(manager, "RefineryFirstRefuses", mine), Is.EqualTo(true));
			Assert.That(Invoke(manager, "RefineryFirstRefuses", f.Item(FirstDraw)), Is.EqualTo(false), "a small item may go");
			Assert.That(Invoke(manager, "RefineryFirstRefuses", f.Item(Refinery)), Is.EqualTo(false));
			Assert.That(Invoke(manager, "RefineryFirstRefuses", f.Item(Expensive)), Is.EqualTo(false), "a power plant may go");

			law.Fields = 0;
			Invoke(manager, "RefineryFirstVisit");
			Assert.That(Invoke(manager, "RefineryFirstRefuses", mine), Is.EqualTo(false), "the next visit starts clean");
		}

		[Test]
		public void AStartedRefineryHasTheFirstCallOnCashUntilTheBankCoversItOrTimeIsUp()
		{
			var f = RefineryFirstFixture(2, true, out _);
			var manager = f.BuildingManager();
			f.Accept(f.Build, Refinery);
			Invoke(f.Owner, "RefineryFirstStarted", f.Build, f.Item(Refinery), new CPos(3, 3));
			Assert.That(f.Owner.RefineryFirstCashHold, Is.True);
			Assert.That(Invoke(manager, "RefineryFirstRefuses", f.Item(FirstDraw)), Is.EqualTo(true), "a new start waits");
			Assert.That(Invoke(manager, "RefineryFirstRefuses", f.Item(Expensive)), Is.EqualTo(false), "a plant does not");

			f.Advance(RefineryFirstCA.CashHoldMaxTicks + 1);
			Assert.That(f.Owner.RefineryFirstCashHold, Is.False, "bounded");
		}

		[Test]
		public void ARichBankHoldsNothing()
		{
			var f = RefineryFirstFixture(5000, true, out _);
			f.Accept(f.Build, Refinery);
			Invoke(f.Owner, "RefineryFirstStarted", f.Build, f.Item(Refinery), new CPos(3, 3));
			Assert.That(f.Owner.RefineryFirstCashHold, Is.False);
		}
	}
}
