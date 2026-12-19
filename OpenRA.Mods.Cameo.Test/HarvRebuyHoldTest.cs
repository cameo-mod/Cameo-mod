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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// HARV-LOSS-01 (RCA CM_01 and CM_02; PT1218 finding 4): after a truck loss, no replacement truck beyond the live count while no field is safe (F1), and the
	// trucks hold beside their refinery until the hold ends (F2, mod-only, through orders). The field threat flag is read by defence and protection.
	[TestFixture]
	public sealed class HarvRebuyHoldTest
	{
		static string RepoRoot()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return dir.FullName;
		}

		// The registry, switch table and ai.yaml are not linked into the test project; they are read from the repository root.
		static string RepoFile(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative)).Replace("\r\n", "\n");

		static string Source(string file) => RepoFile(file); // the callers pass repository-relative paths (OpenRA.Mods.CA/...), which the linked source/ copy does not use

		const string SearchPath = "OpenRA.Mods.CA/Traits/BotModules/HarvesterBotModuleCA.HarvSafe01.cs";
		const string HarvesterPath = "OpenRA.Mods.CA/Traits/BotModules/HarvesterBotModuleCA.cs";
		const string TargetPath = "OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs";

		[Test]
		public void TheRebuyHoldHasItsPriorAndBoundsAndRankFourHundredAndSix()
		{
			Assert.That(HarvSafeCA.RebuyKnob, Is.EqualTo("harv.rebuy_hold_ticks"));
			Assert.That(HarvSafeCA.RebuyPrior, Is.EqualTo(900));
			Assert.That(HarvSafeCA.MinRebuyHold, Is.EqualTo(60));
			Assert.That(HarvSafeCA.MaxRebuyHold, Is.EqualTo(4000));

			var registry = RepoFile("tools/ai/learnables.yaml");
			Assert.That(registry, Does.Contain("    harv.rebuy_hold_ticks:\n        rank: 406\n"), "the rank after SQUAD-TARGET-VIEW's 402-405");
			Assert.That(registry, Does.Contain("        knob: HarvRebuyHoldTicks\n        bounds: min=60,max=4000,safety_floor=60,unit=ticks\n        prior: 900\n"));
		}

		[Test]
		public void TheHoldIsOnlyInsideItsWindowWithTrucksAndNoSafeField()
		{
			Assert.That(HarvSafeCA.RebuyHoldActive(holdUntil: 100, now: 50, liveTrucks: 2, anySafeField: false), Is.True, "inside the window, trucks live, no safe field: hold");
			Assert.That(HarvSafeCA.RebuyHoldActive(holdUntil: 100, now: 100, liveTrucks: 2, anySafeField: false), Is.False, "the window has passed: decay exit");
			Assert.That(HarvSafeCA.RebuyHoldActive(holdUntil: 100, now: 50, liveTrucks: 0, anySafeField: false), Is.False, "no live trucks: economy exit");
			Assert.That(HarvSafeCA.RebuyHoldActive(holdUntil: 100, now: 50, liveTrucks: 2, anySafeField: true), Is.False, "a safe field exists: the normal order path");
		}

		[Test]
		public void TheTruckTargetNeverExceedsTheLiveCountWhileHeld()
		{
			Assert.That(HarvSafeCA.RebuyHoldCap(10, 3), Is.EqualTo(3), "no replacement beyond the live count");
			Assert.That(HarvSafeCA.RebuyHoldCap(2, 5), Is.EqualTo(2), "a target already below the live count stays");
			Assert.That(HarvSafeCA.RebuyHoldCap(5, -1), Is.EqualTo(0), "never negative");
		}

		[Test]
		public void TheQuotaIsCappedByTheHoldInTheUnitBuilder()
		{
			var target = Source(TargetPath);

			Assert.That(target, Does.Contain("if (harvesterModule.RebuyHoldOn())"), "the quota reads the hold");
			Assert.That(target, Does.Contain("harvesterTarget = HarvSafeCA.RebuyHoldCap(harvesterTarget, harvestersLive);"));
		}

		[Test]
		public void TheFieldChoiceHoldsTheTrucksInsteadOfEnteringAnUnsafeField()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("return RebuyHoldOn() ? Array.Empty<CPos>() : targets;"), "no target during a hold with no safe field");
		}

		[Test]
		public void TheHoldRearmsEachWorkingTruckAndReleasesThroughTheOrderPath()
		{
			var src = Source(SearchPath);
			var harvester = Source(HarvesterPath);

			Assert.That(harvester, Does.Contain("HarvRebuyHoldTick(bot);"), "the tick runs before the idle scan");
			Assert.That(src, Does.Contain("if (!HarvRebuyHoldDue(a))\n\t\t\t\t\tcontinue;"), "a truck is armed only when the decision says so");
			Assert.That(src, Does.Contain("return activity is FindAndDeliverResources or HarvestResource;"), "an empty working truck is re-armed only while it harvests or finds ore");
			Assert.That(src, Does.Contain("return activity is HarvestResource;"), "a loaded truck already delivering is left alone");
			Assert.That(src, Does.Contain("if (a.IsIdle)\n\t\t\t\treturn !harvester.IsEmpty;"), "an idle loaded truck is ForceDocked (N2)");
			Assert.That(src, Does.Contain("now - last < HarvRebuyHoldArmTicks"), "re-armed at most once per interval (the engine re-queues after every dock)");
			Assert.That(src, Does.Contain("bot.QueueOrder(new Order(\"Move\", self, Target.FromCell(world, loc), false));"), "an empty truck is moved beside its refinery");
			Assert.That(src, Does.Contain("harvestersNeedingOrders.Push(wrapper);"), "the release goes through the normal order path");
			Assert.That(src, Does.Contain("wrapper.NoResourcesCooldown = 0;"), "the release is not held back by the no-resources cooldown");
			Assert.That(src, Does.Not.Contain("Harvester.Hold"), "no engine-side flag (Orchestrator ruling: no engine slice)");
		}

		[Test]
		public void ALoadedTruckDocksFirstWithForceDockNotAMoveWithCargo()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("if (!harvester.IsEmpty)"), "the loaded case is tested on the cargo, as RetreatToDock does");
			Assert.That(src, Does.Contain("bot.QueueOrder(new Order(\"ForceDock\", self, Target.FromActor(dock.Value.Actor), false));"), "a loaded truck docks; it is not moved with its load");
		}

		[Test]
		public void TheExitAndTheCapReadOneLiveCount()
		{
			var src = Source(SearchPath);
			var target = Source(TargetPath);

			Assert.That(target, Does.Contain("harvesterModule.NoteLiveHarvesters(harvestersLive);"), "the unit builder hands over the cap's own count");
			Assert.That(src, Does.Contain("public void NoteLiveHarvesters(int live) => harvHoldLive = live;"));
			Assert.That(src, Does.Contain("HarvSafeCA.RebuyHoldActive(harvRebuyHoldUntil, now, harvHoldLive, AnySafeFieldCached())"), "the hold's exit reads that same count");
			Assert.That(src, Does.Not.Contain("harvestersIndex.Actors.Count(a => !a.IsDead && a.IsInWorld)"), "no second count inside the hold");
		}

		[Test]
		public void TheLossOpensTheHoldOnlyWhenTheRowIsOn()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("if (HarvRebuyHoldRowOn)\n\t\t\t\t\tharvRebuyHoldUntil = now + HarvRebuyHoldTicks();"), "a lost truck opens the hold for the learned window");
			Assert.That(src, Does.Contain("bool HarvRebuyHoldRowOn => Info.HarvRebuyHold01 && HarvSafeOn && !ablateHarvRebuyHold.Off(player, AblationIds.HarvRebuyHold01);"));
		}

		[Test]
		public void TheFieldThreatFlagIsReadableAndLogged()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("public bool FieldThreatenedAt(CPos cell)"), "defence and protection read the flag");
			Assert.That(src, Does.Contain("HarvSafeRow(\"field_threatened\", key, 0, 0);"), "a fresh stamp is a DEV row");
		}

		[Test]
		public void TheRetreatRefusalsAreRowed()
		{
			var src = Source(SearchPath);

			Assert.That(src, Does.Contain("HarvSafeRefusal(self, \"claimed\");"));
			Assert.That(src, Does.Contain("HarvSafeRefusal(self, \"air\");"));
			Assert.That(src, Does.Contain("HarvSafeRefusal(self, \"dock_reserved\");"));
		}

		[Test]
		public void TheRowHasItsArmAndSwitchRowAndAblationId()
		{
			Assert.That(AblationIds.HarvRebuyHold01, Is.EqualTo("harv_rebuy_hold_01"));

			var switches = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("  harv_rebuy_hold_01: restraint "));
			Assert.That(switches, Does.Contain("  harv_rebuy_hold_01:                # HARV-LOSS-01"));

			var ai = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(ai, Does.Contain("\t\tHarvRebuyHold01: true\n"));

			var harvester = Source(HarvesterPath);
			Assert.That(harvester, Does.Contain("public readonly bool HarvRebuyHold01 = false;"));
		}

		[Test]
		public void TheRestraintBudgetPinMovesByOneRow()
		{
			var pin = RepoFile("tools/tests/test_increment_restraint_budget.py");

			Assert.That(pin, Does.Contain("{\"restraint\": 91, \"capability\": 96, \"neutral\": 63}"), "12-19 integrated stack recount: CLEAR-PLAN and squad drain restraints, ore-view, scout and guerrilla capabilities");
		}
	}
}
