#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is made available under the GNU General Public License
 * version 3 or any later version. See COPYING for details.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-UB-SHARED-LISTS-01 (PERF_12BOT_FABLE_01 U2, U3, E3): shared per-tick lists for all bots. Decision-neutral: the same items in the same order as the walks they replace.
	[TestFixture]
	public sealed class PerfUbSharedLists01Test
	{
		sealed class Queue(int id, string owner, string type)
		{
			public readonly int Id = id;
			public readonly string Type = type;
			public string Owner = owner;
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static SharedQueueIndex<string, Queue> NewIndex() => new(q => q.Owner, q => q.Type);

		static int[] OfType(SharedQueueIndex<string, Queue> index, Queue[] queues, int stamp, string owner, string type)
		{
			var ids = new List<int>();
			foreach (var q in index.OfType(queues, stamp, owner, type))
				ids.Add(q.Id);

			return ids.ToArray();
		}

		static int[] OfOwner(SharedQueueIndex<string, Queue> index, Queue[] queues, int stamp, string owner)
		{
			var ids = new List<int>();
			foreach (var q in index.OfOwner(queues, stamp, owner))
				ids.Add(q.Id);

			return ids.ToArray();
		}

		static Queue[] Mixed(int count)
		{
			string[] owners = ["red", "blue", "green"];
			string[] types = ["Infantry", "Vehicle"];
			return Enumerable.Range(0, count).Select(i => new Queue(i, owners[i * 7 % 3], types[i * 5 / 3 % 2])).ToArray();
		}

		[Test]
		public void EveryChainEqualsTheFullWalkInTheSameOrder()
		{
			var queues = Mixed(60);
			var index = NewIndex();
			foreach (var owner in new[] { "red", "blue", "green", "nobody" })
			{
				Assert.That(OfOwner(index, queues, 1, owner), Is.EqualTo(queues.Where(q => q.Owner == owner).Select(q => q.Id)), owner);
				foreach (var type in new[] { "Infantry", "Vehicle", "infantry", "Naval", null })
					Assert.That(OfType(index, queues, 1, owner, type), Is.EqualTo(queues.Where(q => q.Owner == owner && q.Type == type).Select(q => q.Id)), $"{owner} {type}");
			}
		}

		[Test]
		public void AnOwnerChangeInTheSameTickIsSeenWithTheNextStamp()
		{
			var queues = Mixed(12);
			var index = NewIndex();
			var moved = queues.First(q => q.Owner == "red");
			Assert.That(OfOwner(index, queues, 5, "red"), Does.Contain(moved.Id));

			// Same array (same tick), but the actor left the world and came back under its new owner: the stamp moved.
			moved.Owner = "blue";
			Assert.That(OfOwner(index, queues, 7, "red"), Does.Not.Contain(moved.Id));
			Assert.That(OfOwner(index, queues, 7, "blue"), Is.EqualTo(queues.Where(q => q.Owner == "blue").Select(q => q.Id)));
		}

		[Test]
		public void ANewArrayIsReadAgainAndAnEmptyOneGivesNothing()
		{
			var index = NewIndex();
			var first = Mixed(12);
			_ = OfOwner(index, first, 1, "red");
			Queue[] next = [new(100, "red", "Vehicle")];
			Assert.That(OfOwner(index, next, 1, "red"), Is.EqualTo(new[] { 100 }), "the next tick's array, same stamp");
			Assert.That(OfOwner(index, [], 1, "red"), Is.Empty);
			Assert.That(OfType(index, [], 2, "red", "Vehicle"), Is.Empty);
		}

		[Test]
		public void AChainThatIsStillReadKeepsItsOwnLinksAcrossARebuild()
		{
			var queues = Mixed(30);
			var index = NewIndex();
			var expected = queues.Where(q => q.Owner == "green").Select(q => q.Id).ToArray();
			var ids = new List<int>();
			foreach (var q in index.OfOwner(queues, 1, "green"))
			{
				ids.Add(q.Id);
				_ = OfOwner(index, Mixed(4), ids.Count + 1, "red");
			}

			Assert.That(ids, Is.EqualTo(expected));
		}

		[Test]
		public void AStampedListIsBuiltOncePerStamp()
		{
			var scans = 0;
			var list = new StampedList<string, int>(key => { scans++; return [key.Length, scans]; });
			var kept = list.Get("world", 0);
			Assert.That(list.Get("world", 0), Is.SameAs(kept));
			Assert.That(list.Get("world", 1), Is.EqualTo(new[] { 5, 2 }));
			Assert.That(scans, Is.EqualTo(2));
		}

		[Test]
		public void EveryReaderStillTestsItsOwnLiveState()
		{
			var utils = Source("mods/CA/AIUtils.cs");
			Assert.That(utils, Does.Contain(
				".OfType(SharedQueues(world), WorldActorStamp.Of(world), player, category))\n\t\t\t\tif (a.Actor.Owner == player && a.Trait.Enabled)\n\t\t\t\t\tyield return a.Trait;"));
			Assert.That(utils, Does.Contain(
				".OfOwner(SharedQueues(world), WorldActorStamp.Of(world), player))\n\t\t\t\tif (a.Actor.Owner == player && a.Trait.Enabled)\n\t\t\t\t\tyield return a.Trait;"));

			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			Assert.That(engineer, Does.Contain(
				"var a = site.Actor;\n\t\t\t\t\tif (!a.CanBeViewedByPlayer(player) || a.IsDead || !a.IsInWorld || a.Owner == player)\n\t\t\t\t\t\tcontinue;"));

			var sites = Source("mods/Cameo/Traits/BotModules/SharedCaptureSites.cs");
			foreach (var perBot in new[] { "CanBeViewedByPlayer", "RelationshipWith", ".Owner", "Shroud", "Visible" })
				Assert.That(sites, Does.Not.Contain(perBot), "the shared list holds nothing that depends on the bot or the fog");
		}

		[Test]
		public void TheQueuedCapturersAreCountedOncePerTickAndCheckedInDev()
		{
			var builder = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(builder, Does.Contain("queuedCapturersCached = CountCapturers(AIUtils.FindEnabledQueues(player));"));
			Assert.That(builder.Split("queuedCapturersCached = ").Length - 1, Is.EqualTo(1));
			foreach (var (file, uses) in new[]
			{
				("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs", "queuedCapturersUses++ % 8 != 0"),
				("mods/CA/AIUtils.cs", "queueIndexUses++ % 8 != 0"),
				("mods/Cameo/Traits/BotModules/SharedCaptureSites.cs", "uses++ % 8 != 0"),
			})
				Assert.That(Source(file), Does.Contain(uses), file);
		}
	}
}
