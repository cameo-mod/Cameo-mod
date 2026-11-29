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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CR-019: with the row on, a scout request skips a disabled production module; with it off, the original first-builder pick.
	[TestFixture]
	public sealed class CrScoutBuilderTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static System.Collections.Immutable.ImmutableArray<MiniYamlNode> Player() => MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;

		[Test]
		public void ADisabledBuilderIsNeverChosenWhenTheRowIsOn()
		{
			Assert.That(ScoutBotModule.RequestBuilderEligible(true, false, 0), Is.False);
			Assert.That(ScoutBotModule.RequestBuilderEligible(true, true, 1), Is.False);
			Assert.That(ScoutBotModule.RequestBuilderEligible(true, true, 0), Is.True);
		}

		[Test]
		public void WithTheRowOffTheOriginalPickStandsIncludingDisabledBuilders()
		{
			Assert.That(ScoutBotModule.RequestBuilderEligible(false, false, 0), Is.True);
			Assert.That(ScoutBotModule.RequestBuilderEligible(false, true, 1), Is.False);
		}

		[Test]
		public void AnEnabledBuilderAfterADisabledOneIsTheFallback()
		{
			var builders = new[] { (Enabled: false, Requested: 0), (Enabled: true, Requested: 0) };
			Assert.That(Array.FindIndex(builders, b => ScoutBotModule.RequestBuilderEligible(true, b.Enabled, b.Requested)), Is.EqualTo(1));
			Assert.That(Array.FindIndex(builders, b => ScoutBotModule.RequestBuilderEligible(false, b.Enabled, b.Requested)), Is.EqualTo(0));
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedOnGenericbotOnly()
		{
			Assert.That(AblationIds.ScoutRequestEnabledBuilder, Is.EqualTo("scout_request_enabled_builder"));
			var scout = Player().Single(n => n.Key == "ScoutBotModule").Value.Nodes;
			Assert.That(scout.Single(n => n.Key == "RequiresCondition").Value.Value, Is.EqualTo("genericbot"));
			Assert.That(scout.Single(n => n.Key == "RequestEnabledBuilder").Value.Value, Is.EqualTo("true"));
		}
	}
}
