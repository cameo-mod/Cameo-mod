// MCV-ABORT-FIELD-01 (row mcv_abort_field_01): after an en-route abort the MCV is offered the aborted field or a nearer one, for a bounded time. Pure tests and source pins.
using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using AbortField = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.McvAbortField;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class McvAbortField01Test
	{
		const string Planner = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheAbortIsRememberedForABoundedTimeOnly()
		{
			Assert.That(AbortField.Live(13730, 13730, 600), Is.True);
			Assert.That(AbortField.Live(13730, 14329, 600), Is.True);
			Assert.That(AbortField.Live(13730, 14330, 600), Is.False, "no wait without an end");
			Assert.That(AbortField.Live(13730, 13730, 0), Is.False, "0 = never remembered");
			Assert.That(AbortField.Live(13730, 13731, -5), Is.False);
			Assert.That(AbortField.Live(int.MinValue / 2, int.MaxValue, 600), Is.False, "no overflow");
		}

		// The shape seen in game 2: base in the west, the MCV half way to a field in the east when it aborts.
		[Test]
		public void AFarFieldIsNotOfferedAndANearOneIs()
		{
			var home = new CPos(15, 30);
			var mcv = new CPos(50, 28);
			var aborted = new CPos(76, 26);
			Assert.That(AbortField.Near(mcv, home, aborted, new CPos(60, 40)), Is.True, "nearer to the MCV than the aborted field");
			Assert.That(AbortField.Near(mcv, home, aborted, new CPos(17, 32)), Is.True, "next to the base: no farther from the base than the aborted field");
			Assert.That(AbortField.Near(mcv, home, aborted, new CPos(100, 90)), Is.False, "farther from both");
			Assert.That(AbortField.Near(mcv, home, aborted, aborted), Is.True, "the same distance counts as near");
		}

		[Test]
		public void WithoutABaseOnlyTheDistanceFromTheMcvCounts()
		{
			var mcv = new CPos(50, 28);
			var aborted = new CPos(76, 26);
			Assert.That(AbortField.Near(mcv, null, aborted, new CPos(17, 32)), Is.False);
			Assert.That(AbortField.Near(mcv, null, aborted, new CPos(40, 28)), Is.True);
		}

		// Workhorse F1 (MCV 1213, ticks 12,663 and 12,975: aborted by an enemy zone with no enemy in view, threat -1).
		[Test]
		public void AZoneAbortIsNotClearWhileTheMcvOrTheFieldIsStillInTheZone()
		{
			Assert.That(AbortField.Clear(true, false, -1, 14), Is.False, "the MCV still stands in the zone that aborted it");
			Assert.That(AbortField.Clear(false, true, -1, 14), Is.False, "the field lies in a live zone");
			Assert.That(AbortField.Clear(false, false, -1, 14), Is.True, "outside every zone and nothing in view");
			Assert.That(AbortField.Clear(false, false, 14, 14), Is.False, "an armed enemy at the threat distance");
			Assert.That(AbortField.Clear(false, false, 0, 14), Is.False);
			Assert.That(AbortField.Clear(false, false, 15, 14), Is.True, "in view but beyond the threat distance");
		}

		// Workhorse F2: a field is tried again early at most once per MCV.
		[Test]
		public void TheSecondAbortOfTheSameFieldGetsTheNormalPark()
		{
			Assert.That(AbortField.ParkEnd(0, 10000, 600, 3000, true), Is.EqualTo(10600));
			Assert.That(AbortField.ParkEnd(0, 10312, 600, 3000, false), Is.EqualTo(13312), "no short park a second time");
			Assert.That(AbortField.ParkEnd(0, 10000, 0, 3000, true), Is.EqualTo(10001), "a return time of 0 still parks for one tick");
		}

		// Workhorse F3: a park that already ends later is never shortened.
		[Test]
		public void ALongerParkFromBeforeIsKept()
		{
			Assert.That(AbortField.ParkEnd(12500, 10000, 600, 3000, true), Is.EqualTo(12500));
			Assert.That(AbortField.ParkEnd(10300, 10000, 600, 3000, true), Is.EqualTo(10600), "an older park that ends sooner gives way");
			Assert.That(AbortField.ParkEnd(14000, 10000, 600, 3000, false), Is.EqualTo(14000));
		}

		[Test]
		public void TheWiring()
		{
			var planner = Source(Planner + ".cs");
			Assert.That(planner, Does.Contain("public readonly bool McvAbortField = false;"), "code default off");
			Assert.That(planner, Does.Contain("public readonly int McvAbortReturnTicks = 600;"));
			Assert.That(planner, Does.Contain("var abortNearOnly = safe != null && McvAbortFieldAsk(safe, mcv, tick, out abortedField, out abortedCentre);"), "one ask per site request, only with MCV-SAFE");

			// The near test stands before the park test and before the reachability test, so it costs no path query.
			var near = planner.IndexOf("if (abortNearOnly && f.Index != abortedField && !McvAbortField.Near(mcv.Location, baseCenter, abortedCentre, f.Center))\n\t\t\t\t\treturn false;", StringComparison.Ordinal);
			var parked = planner.IndexOf("if (parkedUntil.TryGetValue(f.Index, out var until) && tick < until)\n\t\t\t\t\treturn false;", StringComparison.Ordinal);
			Assert.That(near, Is.GreaterThan(0));
			Assert.That(parked, Is.GreaterThan(near), "the old park test is unchanged and still applies to every field");

			var part = Source(Planner + ".McvAbortField01.cs");
			Assert.That(part, Does.Contain("bool McvAbortFieldOn => Info.McvAbortField && !ablateMcvAbortField.Off(player, AblationIds.McvAbortField01);"));
			Assert.That(part, Does.Contain("if (track.Field < 0 || !McvAbortFieldOn)\n\t\t\t\treturn;"), "row off = nothing remembered, the ParkTicks park stays");
			Assert.That(part, Does.Contain("until == track.AbortParkUntil && parkedUntil.Remove(field);"), "only the abort's own park is lifted");
			Assert.That(part, Does.Not.Contain("pathFinder").And.Not.Contain("QueueOrder"), "no path search and no order");
			Assert.That(AblationIds.McvAbortField01, Is.EqualTo("mcv_abort_field_01"));

			var guard = Source(Planner + ".McvSafe.cs");
			Assert.That(guard, Does.Contain("parkedUntil[track.Field] = now + Info.ParkTicks;\n\n\t\t\t\t// MCV-ABORT-FIELD-01"), "the old park line stays; the note runs after it");
			Assert.That(guard, Does.Contain("var parkedBefore = track.Field >= 0 && parkedUntil.TryGetValue(track.Field, out var parkEnd) ? parkEnd : 0;\n\t\t\t\tif (track.Field >= 0)"), "read before the old line overwrites it");
			Assert.That(guard, Does.Contain("McvAbortFieldNote(track, now, threatCells, abortMargin, parkedBefore);"));
			Assert.That(part, Does.Contain("var first = (track.AbortShortUsed ??= new System.Collections.Generic.HashSet<int>()).Add(track.Field);"), "once per MCV and field");
			Assert.That(part, Does.Contain("McvSafePolicyCA.InZone(mcv.Location, safe.Zones, tick, track.AbortMarginCells),\n\t\t\t\tMcvSafePolicyCA.InZone(centre, safe.Zones, tick, track.AbortMarginCells),"), "the zone test of the abort, for the MCV and the field");

			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tMcvAbortField: true\n"), "armed for the generic bots");
		}
	}
}
