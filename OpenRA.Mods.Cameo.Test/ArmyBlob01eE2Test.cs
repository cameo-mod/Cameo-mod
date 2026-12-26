#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// ARMY-BLOB-01 F1e E2 (row wave_bar_value_aware; pending/ARMY_BLOB_01_F1E_DESIGN_01.md b04bfea8, Fable PASS C2/C3; S12 E2 delta; S13 T8 + T11): the WAVE-MIN unit bar follows
	/// the value of the eligible combat roster, only drops, and is one bar per team order.
	/// </summary>
	[TestFixture]
	public sealed class ArmyBlob01eE2Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";

		[Test]
		public void AHeavyRosterLaunchesWithFewerHeadsALightOneKeepsTheTierBar()
		{
			// Tier bars 12 units / 6000 value (Hard), learned floor at its prior 6.
			Assert.That(WaveBarValueAware.UnitBar(12, 6000, 9, 9 * 700, 6), Is.EqualTo(9), "heavy (mean 700): ceil(6000 / 700) = 9");
			Assert.That(WaveBarValueAware.UnitBar(12, 6000, 20, 20 * 300, 6), Is.EqualTo(12), "light (mean 300): 20 needed, capped at the tier bar");
			Assert.That(WaveBarValueAware.UnitBar(12, 6000, 3, 3 * 3000, 6), Is.EqualTo(6), "very heavy: never below the learned floor");
			Assert.That(WaveBarValueAware.UnitBar(12, 6000, 3, 3 * 3000, 3), Is.EqualTo(3), "the floor at its safety minimum");
		}

		[Test]
		public void TheBarNeverRisesOnAnyTierAndTheFloorIsClampedToTheTierBar()
		{
			// Fable C2: a low tier whose unit bar is below the floor is never raised by it.
			Assert.That(WaveBarValueAware.UnitBar(4, 2000, 4, 4 * 1000, 6), Is.EqualTo(4), "floor 6 is clamped to the tier bar 4");
			Assert.That(WaveBarValueAware.UnitBar(4, 2000, 4, 4 * 1000, 3), Is.EqualTo(3));
			Assert.That(WaveBarValueAware.UnitBar(0, 6000, 9, 9000, 6), Is.EqualTo(0), "no unit bar (noob) stays none");

			var values = new long[] { 0, 1, 999, 2000, 5999, 6000, 6300, 9000, 60000 };
			for (var tier = 0; tier <= 15; tier++)
				foreach (var valueBar in new[] { 0, 1000, 6000 })
					for (var units = 0; units <= 20; units++)
						foreach (var value in values)
							for (var floor = 0; floor <= 14; floor++)
							{
								var bar = WaveBarValueAware.UnitBar(tier, valueBar, units, value, floor);
								var label = $"tier {tier} valueBar {valueBar} units {units} value {value} floor {floor}";
								Assert.That(bar, Is.LessThanOrEqualTo(tier), label + ": the bar only drops");
								if (bar < tier)
								{
									Assert.That(value, Is.GreaterThanOrEqualTo((long)valueBar), label + ": only a combat roster that carries the value bar alone lowers it");
									Assert.That((long)bar * value, Is.GreaterThanOrEqualTo((long)valueBar * units), label + ": bar units at the roster mean carry the value bar");
									Assert.That(bar, Is.GreaterThanOrEqualTo(Math.Min(Math.Max(floor, 1), tier)), label + ": never below the clamped floor");
								}
							}
		}

		[Test]
		public void AnEmptyOrSupportOnlyOrUnderValuedRosterKeepsTheTierBar()
		{
			// S12 E2 / S13 T11: empty = the ordinary no-ready path, no division; a support unit bought for its value is not in the eligible roster.
			Assert.That(WaveBarValueAware.UnitBar(12, 6000, 0, 0, 6), Is.EqualTo(12), "empty eligible roster");
			Assert.That(WaveBarValueAware.UnitBar(12, 6000, 2, 0, 6), Is.EqualTo(12), "worthless roster: no division by zero");
			Assert.That(WaveBarValueAware.UnitBar(12, 6000, 8, 8 * 700, 6), Is.EqualTo(12), "8 heavy units (5600) do not carry the 6000 bar alone: a support unit cannot make up the rest");
			Assert.That(WaveBarValueAware.UnitBar(12, 0, 9, 6300, 6), Is.EqualTo(12), "no value bar: nothing to stand in for heads");
			Assert.That(WaveBarValueAware.UnitBar(12, 6000, -3, 6300, 6), Is.EqualTo(12));
		}

		[Test]
		public void OneBarPerOrderGenerationFromLaunchToTimeout()
		{
			var gen = new WaveBarGeneration();
			Assert.That(gen.Read(WaveBarGeneration.NoOrder, 9, 12), Is.EqualTo(9), "no order: the live bar (the launch question)");
			Assert.That(gen.Read(WaveBarGeneration.NoOrder, 12, 12), Is.EqualTo(12), "no order: still live");
			Assert.That(gen.Freeze(WaveBarGeneration.NoOrder, 9), Is.False, "no order, no generation");

			// Fable E2 review F2: reading never writes. A reader of a generation that is not frozen yet (e.g. a DEV-only log row) gets the live bar and stores nothing.
			Assert.That(gen.Read(7, 12, 12), Is.EqualTo(12));
			Assert.That(gen.IsFrozen(7), Is.False, "a read did not freeze");

			Assert.That(gen.Freeze(7, 9), Is.True, "the writer freezes the launch bar once");
			Assert.That(gen.IsFrozen(7), Is.True);
			Assert.That(gen.Freeze(7, 12), Is.False, "write-once: a later join cannot replace it");
			Assert.That(gen.Read(7, 12, 12), Is.EqualTo(9), "losses or eligibility changes after the launch change the force, never the requirement");
			Assert.That(gen.Read(7, 3, 12), Is.EqualTo(9));
			Assert.That(gen.Read(7, 12, 8), Is.EqualTo(8), "never above the seat's current tier bar");

			Assert.That(gen.Read(8, 11, 12), Is.EqualTo(11), "the next order reads live until its own freeze");
			Assert.That(gen.Freeze(8, 11), Is.True);
			Assert.That(gen.Seq, Is.EqualTo(8));
		}

		[Test]
		public void ARosterThatLaunchesUnderE2AlsoPassesThePushBarAndTheTimeoutPush()
		{
			// Fable C3: launch, TeamLeadPushHeld (arrived bar) and TeamLeadBarTimeoutPush judge one order with the same bar, so a blob that launched at 9 heavy units
			// is not held, timed out below the plain bar and dissolved (the F1d F1 loop). Defaults: TeamLeadJoinMinUnits 3, TeamLeadBarArrivedPercent 75, TeamLeadPushBarMaxTicks 3000.
			const int Units = 9;
			const long Value = 9 * 700;
			var gen = new WaveBarGeneration();
			var launchBar = gen.Read(WaveBarGeneration.NoOrder, WaveBarValueAware.UnitBar(12, 6000, Units, Value, 6), 12);
			Assert.That(WaveMinCA.Passes(Units, Value, launchBar, 6000), Is.True, "the launch passes at 9");

			// Issue freezes from the same roster; afterwards the marching squads leave the census (the live bar would say 12), the frozen 9 holds.
			Assert.That(gen.Freeze(1, WaveBarValueAware.UnitBar(12, 6000, Units, Value, 6)), Is.True);
			var later = gen.Read(1, WaveBarValueAware.UnitBar(12, 6000, 0, 0, 6), 12);
			Assert.That(later, Is.EqualTo(launchBar));
			var needUnits = TeamLeadCA.ArrivedBarUnits(later, Units, 75);
			Assert.That(TeamLeadCA.PushBarPassed(Units, Value, 3, needUnits, 6000), Is.True, "the push bar reads the frozen 9, not 12");
			Assert.That(TeamLeadCA.BarTimeoutPush(1000 + 3000, 1000, 3000, Units, Value, 3, later, 6000), Is.True, "the timeout pushes the blob that launched");
			Assert.That(TeamLeadCA.BarTimeoutPush(1000 + 3000, 1000, 3000, Units, Value, 3, 12, 6000), Is.False, "with the plain 12 it would be dissolved (the loop E2 must not create)");
		}

		[Test]
		public void EveryWaveMinReaderGetsTheValueAwareBarThroughTheOneSource()
		{
			var waveMin = Source(Bots + "SquadManagerBotModuleCA.WaveMin.cs");
			Assert.That(waveMin, Does.Contain("return (WaveBarValueAwareOn ? WaveBarUnits(units, value) : units, value);"));

			var all = string.Empty;
			foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "source", Bots), "SquadManagerBotModuleCA*.cs"))
				all += File.ReadAllText(f).Replace("\r\n", "\n");

			Assert.That(Regex.Matches(all, @"\(int Units, int Value\) WaveMinBars\(\)").Count, Is.EqualTo(1), "one definition");
			Assert.That(Regex.Matches(all, @"WaveMinBars\(\)").Count, Is.EqualTo(24), "the definition and the 23 readers including SMART B2, SMART B5, PUSH-REINFORCE, ATTACK-NET and TEAM-ORDER-FIT");
			var net = Source(Bots + "SquadManagerBotModuleCA.AttackNet.cs");
			Assert.That(Regex.Matches(net, @"WaveMinBars\(\)").Count, Is.EqualTo(2), "ATTACK-NET: the join value bar and the lifted remnant's bars, both from the one source");
			Assert.That(Regex.Matches(all, @"WaveBarUnits\(").Count, Is.EqualTo(2), "the definition and its one caller, WaveMinBars: no reader builds its own bar");

			// M9.03 G3: a DEV build asks the same formula once more with a floor of 1, to see whether the floor decided the bar. It is compiled out of a release build and is
			// never returned; the bar itself still has one call.
			const string DevRead = "#if CAMEO_DEV_LOGGING\n\t\t\tvar natural = WaveBarValueAware.UnitBar(tierUnits, valueBar, units, value, 1);\n"
				+ "\t\t\twaveLiveBinding = FloorDecides(waveBarFloor, tierUnits, natural, Info.TeamLeadJoinMinUnits, waveBarLiveUnits) ? waveBarFloor : 0;\n#endif\n";
			Assert.That(Regex.Matches(all, Regex.Escape(DevRead)).Count, Is.EqualTo(1), "the one DEV read of the formula");
			Assert.That(Regex.Matches(all.Replace(DevRead, string.Empty), @"WaveBarValueAware\.UnitBar\(").Count, Is.EqualTo(1), "one formula");
		}

		[Test]
		public void TheGenerationIsTheLiveTeamOrderAndTheRosterIsTheEligibleCombatCensus()
		{
			var bar = Source(Bots + "SquadManagerBotModuleCA.WaveBar.cs");
			Assert.That(bar, Does.Contain("return order != null && order.Phase != TeamLeadOrderPhase.Done ? order.Seq : WaveBarGeneration.NoOrder;"), "an order is a generation until closed or cancelled");
			Assert.That(bar, Does.Contain("var live = waveBarGeneration.IsFrozen(seq) ? tierUnits : WaveBarLiveUnits(tierUnits, valueBar);"), "the census runs only when the bar is not frozen");

			// Fable E2 review F1/F2: two writers, both while the launch roster is whole; reading never writes.
			var reader = bar[bar.IndexOf("int WaveBarUnits(", StringComparison.Ordinal)..bar.IndexOf("void WaveBarFreeze(", StringComparison.Ordinal)];
			Assert.That(reader, Does.Not.Contain("Freeze("), "WaveBarUnits (every WaveMinBars reader, DEV log rows included) never freezes");
			var lead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(lead, Does.Contain("var order = teamLeadTeam.Issue(teamLeadKey, rally, target, targetActorId, now);\n"
				+ "\t\t\t// ARMY-BLOB-01 F1e E2 (wave_bar_value_aware, Fable review F1): the order's one unit bar is frozen now, from the roster that launched it.\n"
				+ "\t\t\tWaveBarFreeze(order);\n"), "the leader freezes right after the issue, before TeamLeadPincerPlan (which returns early with the pincer-at-push armed)");
			Assert.That(lead, Does.Contain("void TeamLeadJoin(IBot bot, int now)\n\t\t{\n\t\t\tvar order = TeamLeadOpenOrder();\n"
				+ "\t\t\t// ARMY-BLOB-01 F1e E2 (Fable review F1): a member freezes its bar for the order while its pool is still whole (write-once; the leader froze at issue).\n"
				+ "\t\t\tWaveBarFreeze(order);\n"), "a member freezes at the top of its join, before any unit leaves the pool");
			var all = string.Empty;
			foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "source", Bots), "SquadManagerBotModuleCA*.cs"))
				all += File.ReadAllText(f).Replace("\r\n", "\n");
			Assert.That(Regex.Matches(all, @"WaveBarFreeze\(").Count, Is.EqualTo(3), "the definition and the two writers");
			Assert.That(Regex.Matches(all, @"waveBarGeneration\.Freeze\(").Count, Is.EqualTo(1), "only WaveBarFreeze writes the generation");
			Assert.That(bar, Does.Contain("if (waveBarLiveTick == now && waveBarLiveTier == tierUnits && waveBarLiveValueBar == valueBar)\n\t\t\t\treturn waveBarLiveUnits;"), "at most once per tick (PERF)");

			var eligible = bar[bar.IndexOf("bool WaveBarEligible(", StringComparison.Ordinal)..bar.IndexOf("void WaveBarLog(", StringComparison.Ordinal)];
			Assert.That(eligible, Does.Contain("unitCannotBeOrdered(a)"), "alive, own, orderable");
			Assert.That(eligible, Does.Contain("!a.Info.HasTraitInfo<AttackBaseInfo>()"), "combat-capable");
			Assert.That(eligible, Does.Contain("!a.Info.HasTraitInfo<MobileInfo>()"), "arrives with a ground wave");
			Assert.That(eligible, Does.Contain("Info.ArtilleryTypes.Contains(a.Info.Name) || Info.FireSupportTypes.Contains(a.Info.Name)"));
			Assert.That(eligible, Does.Contain("BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner)"), "unleased (UBA)");
			Assert.That(eligible, Does.Contain("(long)health.HP * 100 >= (long)health.MaxHP * System.Math.Clamp(Info.WaveBarHealthyPct, 0, 100)"), "healthy");
		}

		[Test]
		public void TheTimeoutPushIsRecordedAsALivenessOverride()
		{
			// S13 T8: log row only; the approved timeout is unchanged.
			var wiring = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var timeout = wiring[wiring.IndexOf("bool TeamLeadBarTimeoutPush(", StringComparison.Ordinal)..wiring.IndexOf("// TEAM-BLOB-01 telemetry", StringComparison.Ordinal)];
			Assert.That(timeout, Does.Contain("TeamLeadBarTimeoutPushLog(order, now, units, value, minUnits, minValue);\n\t\t\torder.PushTick = now;"));

			var bar = Source(Bots + "SquadManagerBotModuleCA.WaveBar.cs");
			Assert.That(bar, Does.Contain(".Str(\"topic\", \"tl_bar_timeout_push\")"));
			Assert.That(bar, Does.Contain(".Str(\"reason\", \"liveness_override\")"));
			Assert.That(bar, Does.Contain(".Long(\"arrived_value\", value)"));
		}

		[Test]
		public void E2IsOffInCodeArmedInTheSixGenericBlocksAndNeedsWaveMin()
		{
			Assert.That(AblationIds.WaveBarValueAware, Is.EqualTo("wave_bar_value_aware"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCAInfo.ArmyBlob.cs"), Does.Contain("public readonly bool WaveBarValueAware = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tWaveBarValueAware: true\n").Count, Is.EqualTo(6), "armed in the six generic blocks, not in classic");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.WaveBar.cs"),
				Does.Contain("internal bool WaveBarValueAwareOn => Info.WaveBarValueAware && WaveMinActive && !ablateWaveBarValueAware.Off(Player, AblationIds.WaveBarValueAware);"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  wave_bar_value_aware: capability "));
			Assert.That(switches, Does.Contain("\n  wave_bar_value_aware:              # ARMY-BLOB-01 F1e E2."));
			Assert.That(switches, Does.Contain("\n    SquadManagerBotModuleCA:\n      WaveBarValueAware: true\n"));
		}

		[Test]
		public void TheFloorIsALearnedValueWithItsRegistryRow()
		{
			var bar = Source(Bots + "SquadManagerBotModuleCA.WaveBar.cs");
			Assert.That(bar, Does.Contain("TeamLeadRaiderKnob(WaveBarValueAware.FloorKnob, Info.WaveBarMinUnitsFloor,"), "read through IBotLearnedKnobs / RefineryLearn.Resolve");
			Assert.That(WaveBarValueAware.FloorKnob, Is.EqualTo("wave.min_units_floor"));
			Assert.That(WaveBarValueAware.ClampFloor(1), Is.EqualTo(3));
			Assert.That(WaveBarValueAware.ClampFloor(40), Is.EqualTo(12));

			var registry = Source("packaging/learnables.yaml");
			var at = registry.IndexOf("\n    wave.min_units_floor:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0));
			var row = registry.Substring(at) + "\n";
			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			if (following.Success)
				row = row.Substring(0, following.Index + 2);

			Assert.That(row, Does.Contain("\n        rank: 102\n"));
			Assert.That(row, Does.Contain("\n        knob: WaveBarMinUnitsFloor\n"));
			Assert.That(row, Does.Contain("\n        bounds: min=" + WaveBarValueAware.MinFloor + ",max=" + WaveBarValueAware.MaxFloor + ",safety_floor=3,unit=units\n"));
			Assert.That(row, Does.Contain("\n        prior: " + WaveBarValueAware.PriorFloor + "\n"));
			Assert.That(row, Does.Contain("\n        state: frozen_until_training_gate\n"), "the DEV wave credit emits the key, so the fitter must hold it");
			Assert.That(Regex.Matches(registry, @"\n        rank: 102\n").Count, Is.EqualTo(1));
		}
	}
}
