#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-FINISH row G, G-REF-0 (CONSOLIDATE_FINISH_ROW_G_DESIGN_02 sections 3.1 and 4; review conditions C1 and C2): the pure count of the
	// refineries in the base-builder queues, and the DEV row ref_owner_shadow that logs it next to the law's own inputs. No behaviour changes.
	[TestFixture]
	public sealed class RowGRefShadowTest
	{
		static readonly HashSet<string> Refineries = new(StringComparer.Ordinal) { "proc", "proc.td" };

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static IReadOnlyList<(string Item, bool Bound)> Queue(params (string Item, bool Bound)[] entries) => entries;

		static (int All, int Bound, int Unbound, int HeadOnly) Count(params IReadOnlyList<(string Item, bool Bound)>[] queues) =>
			RefineryInFlightCA.Count(queues, Refineries);

		// The law's verdict "at max" with the unbound count (G-REF-1's comparison; G-REF-0 only logs it).
		static bool AtMax(int unclaimed, int unbound) => unclaimed <= unbound;

		[Test]
		public void NoQueuesAndEmptyQueuesCountNothing()
		{
			Assert.That(Count(), Is.EqualTo((0, 0, 0, 0)));
			Assert.That(Count(Queue(), Queue()), Is.EqualTo((0, 0, 0, 0)));
			Assert.That(RefineryInFlightCA.Count(null, Refineries), Is.EqualTo((0, 0, 0, 0)));
		}

		[Test]
		public void ARefineryAtTheHeadIsTheOnlyCaseTheHeadCountSees()
		{
			Assert.That(Count(Queue(("proc", false))), Is.EqualTo((1, 0, 1, 1)));
		}

		[Test]
		public void AnUnboundRefineryBehindAPowerPlantIsCountedButNotAtTheHead()
		{
			Assert.That(Count(Queue(("powr", false), ("proc", false))), Is.EqualTo((1, 0, 1, 0)));
		}

		[Test]
		public void ABoundRefineryBehindAPowerPlantIsNotUnbound()
		{
			Assert.That(Count(Queue(("powr", false), ("proc", true))), Is.EqualTo((1, 1, 0, 0)));
		}

		[Test]
		public void TwoQueuesMixed()
		{
			// Queue 1: a bound refinery at the head, an unbound variant behind it. Queue 2: a barracks, then an unbound refinery. Queue 3: idle.
			var c = Count(Queue(("proc", true), ("proc.td", false)), Queue(("barr", false), ("proc", false)), Queue());
			Assert.That(c, Is.EqualTo((3, 1, 2, 1)));
			Assert.That(c.Bound + c.Unbound, Is.EqualTo(c.All), "every refinery entry is bound or unbound, per entry");
		}

		[Test]
		public void ABoundFlagOnAnotherBuildingIsIgnored()
		{
			Assert.That(Count(Queue(("powr", true), ("barr", true))), Is.EqualTo((0, 0, 0, 0)));
			Assert.That(Count(Queue(("powr", true), ("proc", false))), Is.EqualTo((1, 0, 1, 0)));
		}

		[Test]
		public void BindingsWithoutAQueuedItemAreNeverSubtracted()
		{
			// C1 (a): a live reservation whose refinery is not queued yet. C1 (b): a pending commit whose READY item already left the queue.
			// The count takes queue entries only, so neither can lower the unbound count: nothing queued = bound 0 and unbound 0.
			Assert.That(Count(Queue(("powr", false))), Is.EqualTo((0, 0, 0, 0)));

			// One unbound refinery stays unbound whatever bindings exist elsewhere.
			var c = Count(Queue(("proc", false)));
			Assert.That(c.Unbound, Is.EqualTo(1));
			Assert.That(c.Unbound, Is.GreaterThanOrEqualTo(0));
		}

		[Test]
		public void WorkhorsePinOneAnchorReservedByABoundRefineryBehindPower()
		{
			// Anchors A and B unserved; A is reserved by a demand refinery queued behind a power plant. The planner publishes unclaimed = 1 (B).
			var c = Count(Queue(("powr", false), ("proc", true)));
			Assert.That(c.Unbound, Is.EqualTo(0));
			Assert.That(AtMax(1, c.Unbound), Is.False, "1 <= 0 is false: B may start");
			Assert.That(AtMax(1, c.All), Is.True, "counting the bound refinery would subtract anchor A twice (F1)");
		}

		[Test]
		public void WorkhorsePinTwoUnboundQueuedAndTwoUnclaimed()
		{
			var one = Count(Queue(("powr", false), ("proc", false)));
			Assert.That(AtMax(2, one.Unbound), Is.False, "2 <= 1 is false: one more may start");
			Assert.That(AtMax(2, one.HeadOnly), Is.False);

			var two = Count(Queue(("powr", false), ("proc", false)), Queue(("barr", false), ("proc", false)));
			Assert.That(two.Unbound, Is.EqualTo(2));
			Assert.That(AtMax(2, two.Unbound), Is.True, "2 <= 2: at max, none may start");
			Assert.That(AtMax(2, two.HeadOnly), Is.False, "today's head-only count sees neither");
		}

		[Test]
		public void TheLawLineIsUnchangedAndTheFactionFirstBypassStaysBeforeIt()
		{
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			var from = bb.IndexOf("public bool HasMaxRefineriesFor(ActorInfo candidate, [System.Runtime.CompilerServices.CallerMemberName] string caller = null)", StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThan(0));
			var to = bb.IndexOf("public bool HasAdequateRefineryCount()", from, StringComparison.Ordinal);
			Assert.That(to, Is.GreaterThan(from));
			var body = bb.Substring(from, to - from);

			var lawLine = "\t\t\t\treturn law.UnclaimedAnchorsInReach <= inProduction;\n";
			var lawAt = body.IndexOf(lawLine, StringComparison.Ordinal);
			Assert.That(lawAt, Is.GreaterThan(0), "the law still compares with the head-only count (G-REF-1 changes it, behind a switch)");
			Assert.That(body.IndexOf(lawLine, lawAt + 1, StringComparison.Ordinal), Is.EqualTo(-1));
			Assert.That(body, Does.Contain("if (BuildingsBeingProduced != null && BuildingsBeingProduced.TryGetValue(r, out var n))\n\t\t\t\t\t\tinProduction += n;"));

			var bypass = body.IndexOf("if (!factionHasRefinery)", StringComparison.Ordinal);
			var law = body.IndexOf("var law = RefineryLawProvider();", StringComparison.Ordinal);
			Assert.That(bypass, Is.GreaterThan(0));
			Assert.That(law, Is.GreaterThan(bypass), "F2: the faction-first bypass answers before the law");
			Assert.That(body.IndexOf("return false;", bypass, StringComparison.Ordinal), Is.LessThan(law));
		}

		[Test]
		public void TheShadowRowIsDevOnlyAndReadsNothingBack()
		{
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("RefOwnerShadowDev(\"law\", candidate, inProduction, law.UnclaimedAnchorsInReach <= inProduction, caller);\n\t\t\t\treturn law.UnclaimedAnchorsInReach <= inProduction;"));
			Assert.That(bb, Does.Contain("RefOwnerShadowDev(\"faction_first_bypass\", candidate, -1, false, caller);\n\t\t\t\t\t\treturn false;"));

			// The method is void and Conditional (the call and its arguments leave a release build), and its whole body is inside the DEV block.
			var dev = bb.IndexOf("public void RefOwnerShadowDev(string gate, ActorInfo candidate, int headOnlyUsed, bool verdictNow, string caller)", StringComparison.Ordinal);
			Assert.That(dev, Is.GreaterThan(0));
			Assert.That(bb.LastIndexOf("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]", dev, StringComparison.Ordinal), Is.InRange(dev - 80, dev - 1));
			var body = bb.Substring(dev, bb.IndexOf("public bool HasAdequateRefineryCount()", dev, StringComparison.Ordinal) - dev);
			Assert.That(body, Does.StartWith("public void RefOwnerShadowDev(string gate, ActorInfo candidate, int headOnlyUsed, bool verdictNow, string caller)\n\t\t{\n#if CAMEO_DEV_LOGGING\n"));
			Assert.That(body, Does.Contain("#endif\n\t\t}\n"));
			Assert.That(body, Does.Contain("RefineryInFlightCA.Count(refShadowQueues, Info.RefineryTypes)"));
			Assert.That(body, Does.Contain("if (refShadowLast.TryGetValue(key, out var last) && last == now)\n\t\t\t\treturn;"), "one row per change, never the same row twice in a row");
			Assert.That(body, Does.Contain("if (!refShadowSeen.Add(queue))"), "a queue two managers share is walked once");
			Assert.That(body, Does.Contain("if (refShadowWalkTick != world.WorldTick)\n\t\t\t{\n\t\t\t\trefShadowWalkTick = world.WorldTick;"), "PERF: one queue walk per world tick per player");

			// Bound is decided per queued item; a demand is consumed once.
			Assert.That(bb, Does.Contain("demand.ReservedClaim != null && demand.RefineryProducer == producer && demand.RefineryItem == item && refShadowUsed.Add(demand)"));

			Assert.That(Source("mods/CA/Traits/BotModules/IBotBuildingPickObserver.cs"), Does.Contain("bool orderMarker, bool verdictNow, bool verdictUnbound) { }"), "a default member");

			var dv = Source("mods/Cameo.Dev/AiPlayerTelemetryDev.Coverage.cs");
			var row = dv.Substring(dv.IndexOf("void IBotBuildingPickObserver.RefOwnerShadow(", StringComparison.Ordinal));
			row = row.Substring(0, row.IndexOf("void ObserverRow(", StringComparison.Ordinal));
			Assert.That(row, Does.Contain("ObserverRow(owner, \"ref_owner_shadow\""));
			foreach (var field in new[] { "gate", "candidate", "unclaimed", "head_only_used", "head_only", "all", "bound", "unbound", "done_items", "order_marker", "verdict_now", "verdict_unbound" })
				Assert.That(row, Does.Contain("(b, \"" + field + "\", "), field);
		}

		[Test]
		public void TheBuildAllBypassMarkLeavesTheGateAsItWas()
		{
			var p1 = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");
			var gateText = "if (baseBuilder.Info.RefineryTypes.Contains(name) && baseBuilder.HasMaxRefineriesFor(info)\n\t\t\t\t&& !(baseBuilder.BuildAllListedArmed && baseBuilder.RefineryCountWithQueued() <= 0))\n\t\t\t\treturn false;\n";
			var gate = p1.IndexOf(gateText, StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0));
			var mark = p1.IndexOf("baseBuilder.RefOwnerShadowDev(\"build_all_b_bypass\", info, -1, true, nameof(PipelineBasicFeasible));", gate, StringComparison.Ordinal);
			Assert.That(mark, Is.GreaterThan(gate));
			Assert.That(p1.LastIndexOf("#if CAMEO_DEV_LOGGING", mark, StringComparison.Ordinal), Is.GreaterThan(gate), "the mark is compiled in the DEV build only");
		}
	}
}
