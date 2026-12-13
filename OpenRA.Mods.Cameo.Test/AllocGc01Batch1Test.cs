#region Copyright & License Information
/*
 * Copyright (c) The Cameo Developers (see AUTHORS)
 * This file is part of Cameo, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ALLOC-GC-01 batch 1 (pending/ALLOC_GC_01_DESIGN_FABLE_01.md, section 3 "Details for batch 1" and section 4 test pattern). Behaviour-neutral:
	// the equality tests keep the old LINQ expression as the reference; the allocation tests warm up, then count bytes over 200 calls.
	// Not covered here (they need a World): the item-name set of PlugSpawnerBotModuleCA, the host walk, the coherence atom stream. Those are pinned in the
	// source below and belong to the same-seed before/after replay (identical sync hashes and order stream).
	[TestFixture]
	public sealed class AllocGc01Batch1Test
	{
		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<Owner>k__BackingField")]
		static extern ref OpenRA.Player OwnerField(OpenRA.Actor actor);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<IsInWorld>k__BackingField")]
		static extern ref bool IsInWorldField(OpenRA.Actor actor);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<Disposed>k__BackingField")]
		static extern ref bool DisposedField(OpenRA.Actor actor);

		// Actor.Equals compares ActorID, and an uninitialized actor has ID 0, so every fake would equal every other. Each fake gets its own ID, and the
		// list checks below compare by reference as well.
		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "ActorID")]
		static extern ref uint ActorIdField(OpenRA.Actor actor);

		static uint nextActorId;

		static OpenRA.Player FakePlayer() => (OpenRA.Player)RuntimeHelpers.GetUninitializedObject(typeof(OpenRA.Player));

		static OpenRA.Actor FakeActor(OpenRA.Player owner, bool inWorld = true, bool dead = false)
		{
			var actor = (OpenRA.Actor)RuntimeHelpers.GetUninitializedObject(typeof(OpenRA.Actor));
			OwnerField(actor) = owner;
			IsInWorldField(actor) = inWorld;
			DisposedField(actor) = dead;
			ActorIdField(actor) = ++nextActorId;
			return actor;
		}

		static string Source(string relative) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", relative)).Replace("\r\n", "\n");

		// The reference: the code this batch replaced.
		static (OpenRA.Actor[] Live, Dictionary<OpenRA.Player, OpenRA.Actor[]> ByOwner) Old(IEnumerable<OpenRA.Actor> world)
		{
			var actors = world.Where(a => a.IsInWorld && !a.IsDead).ToArray();
			return (actors, actors.GroupBy(a => a.Owner).ToDictionary(g => g.Key, g => g.ToArray()));
		}

		static void AssertSameRefs(IReadOnlyList<OpenRA.Actor> actual, IReadOnlyList<OpenRA.Actor> expected, string message)
		{
			Assert.That(actual, Has.Count.EqualTo(expected.Count), message);
			for (var i = 0; i < expected.Count; i++)
				Assert.That(ReferenceEquals(actual[i], expected[i]), Is.True, $"{message}: position {i}");
		}

		static void AssertSameAsOld(BotActorBuckets buckets, IEnumerable<OpenRA.Actor> world)
		{
			var (live, byOwner) = Old(world);
			buckets.Rebuild(world);
			AssertSameRefs(buckets.Live, live, "the live list: same actors, same World.Actors order");
			Assert.That(buckets.ByOwner.Keys.Count, Is.EqualTo(byOwner.Count));
			var ownerOrder = buckets.ByOwner.Keys.ToArray();
			var expectedOrder = byOwner.Keys.ToArray();
			for (var i = 0; i < expectedOrder.Length; i++)
				Assert.That(ReferenceEquals(ownerOrder[i], expectedOrder[i]), Is.True, "owners enter in the order their first live actor appears");
			foreach (var kv in byOwner)
				AssertSameRefs(buckets.ByOwner[kv.Key], kv.Value, "each owner list keeps World.Actors order");
		}

		[Test]
		public void TheBucketsEqualTheOldLinqOnInterleavedOwnersDeadAndOutOfWorldActors()
		{
			var a = FakePlayer();
			var b = FakePlayer();
			var c = FakePlayer();
			var world = new List<OpenRA.Actor>
			{
				FakeActor(b), FakeActor(a), FakeActor(b), FakeActor(c, dead: true), FakeActor(c), FakeActor(a, inWorld: false),
				FakeActor(a), FakeActor(c), FakeActor(b), FakeActor(b, dead: true, inWorld: false)
			};

			var buckets = new BotActorBuckets();
			AssertSameAsOld(buckets, world);
			Assert.That(buckets.ByOwner.Keys.First(), Is.SameAs(b), "first-seen owner order, not Player order");
		}

		[Test]
		public void TheBucketsEqualTheOldLinqOnEmptyInputAndAfterARefillWithDifferentActors()
		{
			var a = FakePlayer();
			var b = FakePlayer();
			var buckets = new BotActorBuckets();
			AssertSameAsOld(buckets, new List<OpenRA.Actor>());
			Assert.That(buckets.Live, Is.Empty);
			Assert.That(buckets.ByOwner, Is.Empty);

			AssertSameAsOld(buckets, new List<OpenRA.Actor> { FakeActor(a), FakeActor(b), FakeActor(a) });
			AssertSameAsOld(buckets, new List<OpenRA.Actor> { FakeActor(b), FakeActor(b) });
			Assert.That(buckets.ByOwner.ContainsKey(a), Is.False, "an owner with no live actor this time is not left over from the last rebuild");

			buckets.Release();
			Assert.That(buckets.Live, Is.Empty, "released: no actor reference outlives the rebuild");
			Assert.That(buckets.ByOwner, Is.Empty);
		}

		[Test]
		public void AnOwnerWithNoLiveActorReadsTheSharedEmptyList()
		{
			Assert.That(BotActorBuckets.None, Is.Empty);
			Assert.That(BotActorBuckets.None.Capacity, Is.Zero, "the shared empty list owns no buffer");
		}

		[Test]
		public void TheSteadyStateRefillAllocatesOnlyTheBoxedInputEnumerator()
		{
			var owners = new[] { FakePlayer(), FakePlayer(), FakePlayer(), FakePlayer() };
			var world = new List<OpenRA.Actor>();
			for (var i = 0; i < 4000; i++)
				world.Add(FakeActor(owners[i % owners.Length], inWorld: i % 11 != 0));

			var buckets = new BotActorBuckets();
			for (var i = 0; i < 4; i++)
				buckets.Rebuild(world);

			var before = GC.GetAllocatedBytesForCurrentThread();
			for (var i = 0; i < 200; i++)
				buckets.Rebuild(world);

			// The input is walked through IEnumerable (as World.Actors is): one boxed list enumerator per rebuild, nothing per actor, no array, no dictionary, no closure.
			Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThanOrEqualTo(200 * 48));
			Assert.That(buckets.Live, Has.Count.EqualTo(world.Count(a => a.IsInWorld)));
		}

		[Test]
		public void AListThatGrewPastTheCapIsDroppedOnTheNextReset()
		{
			var owner = FakePlayer();
			var big = new List<OpenRA.Actor>();
			for (var i = 0; i < BotActorBuckets.RetainCapacity + 100; i++)
				big.Add(FakeActor(owner));

			var buckets = new BotActorBuckets();
			buckets.Rebuild(big);
			Assert.That(buckets.Live.Capacity, Is.GreaterThan(BotActorBuckets.RetainCapacity));

			buckets.Rebuild(new List<OpenRA.Actor> { FakeActor(owner) });
			Assert.That(buckets.Live.Capacity, Is.LessThanOrEqualTo(BotActorBuckets.RetainCapacity), "no permanent large buffer after a crowded moment");
			Assert.That(buckets.ByOwner[owner].Capacity, Is.LessThanOrEqualTo(BotActorBuckets.RetainCapacity));
		}

		[Test]
		public void TheLoggedCopyDropsTheActorArrayAndKeepsEverythingElse()
		{
			var owner = FakePlayer();
			var situation = new BotSituation { Tick = 7, Personality = "rush", MainTarget = owner, OwnBuildingSnapshot = new[] { FakeActor(owner) } };
			var copy = situation.CopyWithoutActorRefs();

			Assert.That(copy, Is.Not.SameAs(situation));
			Assert.That(copy.OwnBuildingSnapshot, Is.Null, "the log keeps no actor reference");
			Assert.That(copy.Tick, Is.EqualTo(7));
			Assert.That(copy.Personality, Is.EqualTo("rush"));
			Assert.That(copy.MainTarget, Is.SameAs(owner));
			Assert.That(situation.OwnBuildingSnapshot, Has.Length.EqualTo(1), "the live snapshot still carries its array (ObservedStyleBotModule reads it)");
		}

		[Test]
		public void TheSituationSourceKeepsNothingInReleaseAndOnlyTheCopyInDev()
		{
			var m = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(m.Split("pendingSituations.Add(").Length - 1, Is.EqualTo(1), "one writer of the history");
			Assert.That(m, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t// ALLOC-GC-01 batch 1: the DEV log writer is the only reader; a release build keeps no history. The copy holds no Actor reference.\n\t\t\tpendingSituations.Add(situation.CopyWithoutActorRefs());"));
			Assert.That(m, Does.Not.Contain("pendingSituations.Add(situation);"), "the live snapshot is never put in the history");
			Assert.That(m, Does.Contain("\t\t\t\tpendingSituations.RemoveRange(1000, pendingSituations.Count - 2000);\n#endif\n\t\t\tactorBuckets.Release();"), "the trim is DEV-only too; the buckets are released at the end of the rebuild");
			Assert.That(m, Does.Not.Contain("actors.GroupBy(a => a.Owner)"), "the old per-rebuild group and dictionary are gone");
			Assert.That(m, Does.Not.Contain("Dictionary<OpenRA.Player, Actor[]>"), "the owner lists are lists now");
			Assert.That(m, Does.Contain("internal Actor[] OwnBuildingSnapshot;"), "the published snapshot stays a fresh array");
			Assert.That(m, Does.Contain("var ownBuildings = ownActors.Where(IsBuilding).ToArray();"), "OwnBuildingSnapshot is built fresh each rebuild");
		}

		[Test]
		public void ThePlugSpawnerReadsOneItemSetPerVisitAndNoClosureWalkPerPlugKind()
		{
			var m = Source("mods/Cameo/Traits/BotModules/PlugSpawnerBotModuleCA.cs");
			var tick = m.IndexOf("void IBotTick.BotTick(IBot bot)", StringComparison.Ordinal);
			var loop = m.IndexOf("foreach (var (plugActor, plug) in plugs)", tick, StringComparison.Ordinal);
			var collect = m.IndexOf("CollectQueuedItems(queues, queuedItems);", tick, StringComparison.Ordinal);
			var guard = m.IndexOf("if (plugs.Count == 0)", tick, StringComparison.Ordinal);

			Assert.That(new[] { tick, guard, collect, loop }, Is.Ordered.Ascending, "no plug kind: no read; the set is filled once, before the loop");
			Assert.That(m, Does.Not.Contain("ItemPending"), "the per-kind walk over every queue is gone");
			Assert.That(m, Does.Not.Contain(".Where(x => plug.Hosts.Contains(x.Info.Name))"), "the host test has no closure");
			Assert.That(m.Split("CollectQueuedItems(queues, queuedItems)").Length - 1, Is.EqualTo(1));
			Assert.That(m, Does.Contain("orderGate.MayIssue(plugActor, world.WorldTick, queuedItems.Contains(plugActor))"), "the gate still sees the pending flag of every plug kind on every visit");
		}

		[Test]
		public void TheCoherenceSweepSkipsTheTraitLookupForActorsWhoseInfoLacksTheTrait()
		{
			var m = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var start = m.IndexOf("IEnumerator<RefineryFallbackScan.CoherenceAtom> FallbackCoherenceAtoms(", StringComparison.Ordinal);
			var sweep = m.Substring(start, m.IndexOf("// Rank atoms", start, StringComparison.Ordinal) - start);

			Assert.That(sweep, Does.Contain("if (a.Info.HasTraitInfo<GivesBuildableAreaInfo>())\n\t\t\t\t\tforeach (var gba in a.TraitsImplementing<GivesBuildableArea>())"));
			Assert.That(sweep, Does.Contain("if (a.Info.HasTraitInfo<BaseProviderInfo>())\n\t\t\t\t\tforeach (var bp in a.TraitsImplementing<BaseProvider>())"));
			Assert.That(sweep, Does.Contain("if (a.Info.HasTraitInfo<ReplaceableInfo>())\n\t\t\t\t\tforeach (var rep in a.TraitsImplementing<Replaceable>())"));
			Assert.That(sweep.IndexOf("CoherenceAtom(\n\t\t\t\t\t1, a.ActorID", StringComparison.Ordinal), Is.GreaterThan(0), "the base atom of every actor is still yielded first");
			Assert.That(sweep.IndexOf("1, a.ActorID", StringComparison.Ordinal), Is.LessThan(sweep.IndexOf("2, a.ActorID", StringComparison.Ordinal)));
			Assert.That(sweep.IndexOf("2, a.ActorID", StringComparison.Ordinal), Is.LessThan(sweep.IndexOf("3, a.ActorID", StringComparison.Ordinal)));
			Assert.That(sweep.IndexOf("3, a.ActorID", StringComparison.Ordinal), Is.LessThan(sweep.IndexOf("4, a.ActorID", StringComparison.Ordinal)), "the atom kinds keep their order");
		}
	}
}
