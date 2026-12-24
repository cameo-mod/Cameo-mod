#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGINEER-TRANSPORT-COST-01 (row engineer_transport_cost_01): one capture-run request of the transport commander builds its queue names and live
	// counts once. The scope's answers are compared with the old per-type formulas on random data (granted and refused), its lifetime is tested
	// (nothing survives the request), and source pins prove where the commander opens it and that the refused path still asks for production.
	[TestFixture]
	public sealed class EngineerTransportCost01Test
	{
		sealed record Queue(bool Live, string[] Items);

		sealed record Craft(bool Live, string Name);

		static readonly string[] Types = ["apc", "tran", "lst", "hind", "m113", "carryall"];
		static readonly string[] Categories = ["Vehicle", "Aircraft", "Ship"];

		static string Frans() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Fransbot/Traits/FransTransportCommanderBotModule.cs"))
			.Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text[a..b];
		}

		// The commander's old test, per type: any category has a live queue whose items contain the type.
		static bool OldCanBuild(Dictionary<string, Queue[]> queues, string[] categories, string type) =>
			categories.Distinct().SelectMany(c => queues[c]).Any(q => q.Live && q.Items.Any(item => item == type));

		static Dictionary<string, Queue[]> RandomQueues(Random random) =>
			Categories.ToDictionary(c => c, c => Enumerable.Range(0, random.Next(0, 4))
				.Select(i => new Queue(random.Next(10) < 7, Types.Where(t => random.Next(10) < 3).ToArray())).ToArray());

		[Test]
		public void BuildableAnswerEqualsTheOldTestGrantedAndRefused()
		{
			var random = new Random(20261224);
			var granted = 0;
			var refused = 0;
			for (var round = 0; round < 300; round++)
			{
				var queues = RandomQueues(random);
				var reads = new Dictionary<string, int>();
				var scope = new FransCaptureRequestScope();
				using (scope.Begin(true))
				{
					// Three walks over all types, as the potential check, the assign step and the production walk do.
					for (var walk = 0; walk < 3; walk++)
					{
						foreach (var type in Types)
						{
							var categories = Categories.Where(c => random.Next(2) == 0).ToArray();
							var answer = scope.AnyCategoryBuilds(categories, type,
								c =>
								{
									reads[c] = reads.TryGetValue(c, out var n) ? n + 1 : 1;
									return queues[c];
								},
								q => q.Live, q => q.Items);

							Assert.That(answer, Is.EqualTo(OldCanBuild(queues, categories, type)), $"round {round} type {type}");
							if (answer)
								granted++;
							else
								refused++;
						}
					}
				}

				Assert.That(reads.Values.All(n => n == 1), Is.True, "a category's queues are read once per request");
			}

			Assert.That(granted, Is.GreaterThan(100));
			Assert.That(refused, Is.GreaterThan(100));
		}

		[Test]
		public void DeadOrDisabledQueueNeverGrants()
		{
			var queues = new Dictionary<string, Queue[]>
			{
				["Vehicle"] = [new Queue(false, ["apc"]), new Queue(true, ["m113"])],
				["Aircraft"] = [],
				["Ship"] = [new Queue(true, ["lst"])]
			};

			var scope = new FransCaptureRequestScope();
			using (scope.Begin(true))
			{
				Assert.That(scope.AnyCategoryBuilds<Queue>(["Vehicle"], "apc", c => queues[c], q => q.Live, q => q.Items), Is.False);
				Assert.That(scope.AnyCategoryBuilds<Queue>(["Vehicle"], "m113", c => queues[c], q => q.Live, q => q.Items), Is.True);
				Assert.That(scope.AnyCategoryBuilds<Queue>(["Aircraft", "Ship"], "lst", c => queues[c], q => q.Live, q => q.Items), Is.True);
				Assert.That(scope.AnyCategoryBuilds<Queue>(["Aircraft"], "lst", c => queues[c], q => q.Live, q => q.Items), Is.False);
			}
		}

		[Test]
		public void LiveCountEqualsTheOldCountAndWalksOnce()
		{
			var random = new Random(7);
			for (var round = 0; round < 200; round++)
			{
				var crafts = Enumerable.Range(0, random.Next(0, 40))
					.Select(i => new Craft(random.Next(10) < 8, Types[random.Next(Types.Length)])).ToArray();
				var walks = 0;
				IEnumerable<Craft> Walk()
				{
					walks++;
					foreach (var craft in crafts)
						yield return craft;
				}

				var scope = new FransCaptureRequestScope();
				using (scope.Begin(true))
					foreach (var type in Types.Concat(Types))
						Assert.That(scope.LiveCount(Walk(), c => c.Live, c => c.Name, type), Is.EqualTo(crafts.Count(c => c.Live && c.Name == type)));

				Assert.That(walks, Is.EqualTo(1));
			}
		}

		[Test]
		public void NothingSurvivesTheRequest()
		{
			var scope = new FransCaptureRequestScope();
			using (scope.Begin(false))
				Assert.That(scope.IsOpen, Is.False, "switch off = never open");

			var before = new[] { new Craft(true, "apc"), new Craft(true, "apc") };
			var after = new[] { new Craft(true, "apc") };
			var queuesBefore = new[] { new Queue(true, ["apc"]) };
			var queuesAfter = new[] { new Queue(true, ["tran"]) };

			var outer = scope.Begin(true);
			Assert.That(scope.IsOpen, Is.True);
			var inner = scope.Begin(true);
			inner.Dispose();
			Assert.That(scope.IsOpen, Is.True, "a nested request keeps the outer scope");
			Assert.That(scope.LiveCount(before, c => c.Live, c => c.Name, "apc"), Is.EqualTo(2));
			Assert.That(scope.AnyCategoryBuilds<Queue>(["Vehicle"], "apc", _ => queuesBefore, q => q.Live, q => q.Items), Is.True);
			outer.Dispose();
			Assert.That(scope.IsOpen, Is.False);
			Assert.That(scope.OwnedByType, Is.Null);
			Assert.That(scope.QueuesByCategory, Is.Null);

			// The next request sees the world as it is then: a craft was lost and the factory now builds something else.
			using (scope.Begin(true))
			{
				Assert.That(scope.LiveCount(after, c => c.Live, c => c.Name, "apc"), Is.EqualTo(1));
				Assert.That(scope.AnyCategoryBuilds<Queue>(["Vehicle"], "apc", _ => queuesAfter, q => q.Live, q => q.Items), Is.False);
				Assert.That(scope.AnyCategoryBuilds<Queue>(["Vehicle"], "tran", _ => queuesAfter, q => q.Live, q => q.Items), Is.True);
			}
		}

		[Test]
		public void CommanderOpensTheScopeOnlyInsideSynchronousRequests()
		{
			var frans = Frans();
			Assert.That(frans, Does.Contain("public readonly bool CaptureRequestScope = false;"));
			Assert.That(Count(frans, "using var captureScopeEnd = captureScope.Begin(Info.CaptureRequestScope);"), Is.EqualTo(3));
			Assert.That(Count(frans, "captureScope.Begin("), Is.EqualTo(3));

			var core = Section(frans, "bool TryRequestCaptureRunCore(", "bool IFransCaptureTransportService.TryConsumeDelivered(");
			var open = core.IndexOf("captureScope.Begin(Info.CaptureRequestScope)", StringComparison.Ordinal);
			Assert.That(open, Is.GreaterThan(0));
			Assert.That(open, Is.LessThan(core.IndexOf("HasPotentialTransport(passengers[0]", StringComparison.Ordinal)));

			Assert.That(Section(frans, "bool PotentialWithLookup(", "bool IFransCaptureTransportService.CanPotentiallyTransport("),
				Does.Contain("captureScope.Begin(Info.CaptureRequestScope)"));
			Assert.That(Section(frans, "bool FindStartableCraft(", "List<CPos> PlanJourney("), Does.Contain("captureScope.Begin(Info.CaptureRequestScope)"));
		}

		[Test]
		public void RefusedRequestStillAsksForProductionAndNoWaitIsAdded()
		{
			var frans = Frans();
			var core = Section(frans, "bool TryRequestCaptureRunCore(", "bool IFransCaptureTransportService.TryConsumeDelivered(");
			var refusal = Section(core, "if (!TryAssignExistingTransport(bot, mission))", "foreach (var leg in mission.RunLegs)");
			Assert.That(refusal, Does.Contain("if (queueProduction)"));
			Assert.That(refusal, Does.Contain("RequestBestTransport(bot, mission, landPathAvailable: true);"));
			Assert.That(refusal, Does.Not.Contain("captureScope"));

			// The only wait on a production request stays the mission's own one.
			var walk = Section(frans, "void RequestBestTransport(", "static bool FitsParty(");
			Assert.That(Count(walk, "world.WorldTick < mission.NextProductionRequestTick"), Is.EqualTo(1));
			Assert.That(walk, Does.Not.Contain("captureScope"));
		}

		[Test]
		public void SwitchOffKeepsEveryOldRead()
		{
			var frans = Frans();
			Assert.That(frans, Does.Contain(": world.Actors.Count(a => IsLiveOwnedTransport(a) && a.Info.Name == type);"));
			Assert.That(frans, Does.Contain(": AIUtils.FindQueuesByCategory(player);"));
			Assert.That(frans, Does.Contain("var queues = byCategory ??= AIUtils.FindQueuesByCategory(player);"));
			Assert.That(frans, Does.Contain("q.BuildableItems().Any(item => item.Name == type));"));
			Assert.That(frans, Does.Contain("if (byType == null && (byType = captureScope.OwnedByType) == null)"));

			// Live state is still read at every use: the scope class holds no lease, reservation, cargo or queued item.
			var available = Section(frans, "IEnumerable<Actor> FindAvailableTransports(", "bool IsCheaplyCompatibleTransport(");
			Assert.That(available, Does.Contain(".Where(a => !transportReservations.ContainsKey(a))"));
			Assert.That(available, Does.Contain(".Where(a => !BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))"));
			Assert.That(Section(frans, "int CountPendingProduction(", "bool CanRequestTransportType("), Does.Contain(".Sum(q => q.AllQueued().Count(item => item.Item == type));"));
		}
	}
}
