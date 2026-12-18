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

namespace OpenRA.Mods.Cameo.Test
{
	// AIR-IDLE-01 step 1 (behaviour-neutral): the air exits carry DEV-only rows, and the attack route outcome is an enum.
	// Source pins: the rows are compiled out of an official build, every exit site is named, and the route bool is gone.
	[TestFixture]
	public sealed class AirIdle01Test
	{
		const string States = "mods/CA/Traits/BotModules/Squads/States/AirStatesCA.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		[Test]
		public void TheExitRowsAreDevOnlyAndTheHelperReadsNoSimulationState()
		{
			var src = Source(States);

			Assert.That(src, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tprotected static void AirExitLog(SquadCA owner, string site, string detail)"));
			Assert.That(src, Does.Contain("\t\t\tvar sink = owner.World.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;"), "the row reads only the DEV sink");
			Assert.That(src, Does.Contain("\"topic\", \"air_exit\""));
		}

		[Test]
		public void EverySeventhExitSiteIsNamedOnce()
		{
			var src = Source(States);

			Assert.That(Count(src, "AirExitLog(owner, "), Is.EqualTo(7), "the call sites, one per exit");
			foreach (var site in new[] { "idle_no_target", "idle_to_attack", "attack_random_fallback", "attack_no_target_flee", "attack_unsafe_flee", "attack_route", "flee_to_idle" })
				Assert.That(src, Does.Contain($"\"{site}\""), "site " + site);
		}

		[Test]
		public void TheRouteOutcomeIsAnEnumAndTheOldBoolIsGone()
		{
			var src = Source(States);

			Assert.That(src, Does.Contain("enum RouteOutcome { NotRouted, Routed, Direct }"));
			Assert.That(src, Does.Contain("RouteOutcome routeOutcome = RouteOutcome.NotRouted;"));
			Assert.That(src, Does.Contain("var needRoute = newTarget || routeOutcome == RouteOutcome.NotRouted;"));
			Assert.That(src, Does.Contain("routeOutcome = strikeRoute != null && strikeRoute.Count > 0 ? RouteOutcome.Routed : RouteOutcome.Direct;"));
			Assert.That(src, Does.Not.Contain("routedCurrentTarget"), "the bool is replaced, not kept");
		}

		[Test]
		public void TheIdleNoTargetRowFiresOncePerEpisode()
		{
			var src = Source(States);

			Assert.That(src, Does.Contain("bool loggedNoTarget;"));
			Assert.That(src, Does.Contain("if (!loggedNoTarget)\n\t\t\t\t{\n\t\t\t\t\tloggedNoTarget = true;"), "one row per idle episode, not per tick");
		}
	}
}
