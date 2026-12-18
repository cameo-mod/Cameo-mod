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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>R16-12/13: the engineer demand asks a builder that is proven to serve the request, and counts what is already pending once (live + pending vs desired).</summary>
	[TestFixture]
	public class EngineerRouting01Test
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static string Between(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "missing: " + from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "missing after it: " + to);
			return text.Substring(start, end - start);
		}

		[Test]
		public void APendingCapturerCountsAgainstTheDesiredOnce()
		{
			Assert.That(EngineerBotModule.CapturerNeeded(0, 0, 1), Is.True);
			Assert.That(EngineerBotModule.CapturerNeeded(0, 1, 1), Is.False, "one in production already covers the one desired");
			Assert.That(EngineerBotModule.CapturerNeeded(1, 0, 1), Is.False);
			Assert.That(EngineerBotModule.CapturerNeeded(1, 1, 3), Is.True, "two of three covered: one more");
			Assert.That(EngineerBotModule.CapturerNeeded(1, 2, 3), Is.False);
			Assert.That(EngineerBotModule.CapturerNeeded(0, -5, 1), Is.True, "a bad negative count is clamped, never read as credit");
			Assert.That(EngineerBotModule.CapturerNeeded(0, 0, 0), Is.False);
		}

		[Test]
		public void ABuilderServesOnlyWhenEnabledWithTheItemsQueueAndNoZeroLimit()
		{
			var queues = new[] { "InfantrySQ", "VehicleSQ" };
			Assert.That(EngineerBotModule.BuilderServes(true, queues, new[] { "InfantrySQ" }, false), Is.True);
			Assert.That(EngineerBotModule.BuilderServes(false, queues, new[] { "InfantrySQ" }, false), Is.False, "a disabled module never ticks: the request would be lost");
			Assert.That(EngineerBotModule.BuilderServes(true, queues, new[] { "AircraftSQ" }, false), Is.False, "no queue of this builder builds the item");
			Assert.That(EngineerBotModule.BuilderServes(true, queues, new[] { "InfantrySQ" }, true), Is.False, "UnitLimits <= 0 can never be served");
			Assert.That(EngineerBotModule.BuilderServes(true, null, new[] { "InfantrySQ" }, false), Is.False);
			Assert.That(EngineerBotModule.BuilderServes(true, queues, null, false), Is.False);
		}

		[Test]
		public void TheWiringUsesTheProofAndTheCensus()
		{
			var text = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.cs");
			var request = Between(text, "void RequestCapturer(IBot bot)", "static BotLeasePurpose PurposeOf(");
			Assert.That(request, Does.Contain("unitBuilders.FirstOrDefault(b => BuilderServes(b, name, actorInfo))"));
			Assert.That(request, Does.Not.Contain("RequestedProductionCount(bot, name) == 0"), "the intent store alone no longer picks the builder");

			var pending = Between(text, "int PendingCapturers(IBot bot)", "// ScoutBotModule.RequestScout's contract with the R16-12 proof");
			Assert.That(pending, Does.Contain("IBotProductionCensus"));
			Assert.That(pending, Does.Contain("census?.InFlight(name) ?? 0"));
			Assert.That(pending, Does.Contain("builder is not IDisabledTrait { IsTraitDisabled: true }"), "a disabled builder's requests never get served and do not count");

			var demand = Between(text, "void DemandCapturers(IBot bot, int liveCapturers)", "public static bool CapturerNeeded(");
			Assert.That(demand, Does.Contain("liveCapturers + pending >= Math.Max(0, Info.MaximumDemandCapturers)"));
			Assert.That(demand, Does.Contain("CapturerNeeded(liveCapturers, pending, DemandCapturersDesired("));
		}
	}
}
