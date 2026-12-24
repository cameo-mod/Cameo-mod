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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class ReplacementMapCATest
	{
		static ReplacementMapCA.Fact Unit(string name, string queue, string[] enables, string[] disables, string[] declared = null) =>
			new(name, new HashSet<string> { queue }, new HashSet<string>(enables), new HashSet<string>(disables), declared ?? Array.Empty<string>());

		static ReplacementMapCA Sample() =>
			ReplacementMapCA.Build(new[]
			{
				Unit("rifle", "Infantry", Array.Empty<string>(), new[] { "conscription" }, new[] { "ak47" }),
				Unit("ak47", "Infantry", new[] { "conscription" }, Array.Empty<string>()),
				Unit("dragunov", "Infantry", new[] { "conscription" }, Array.Empty<string>()),
				Unit("tesla", "Vehicle", Array.Empty<string>(), new[] { "heatrayupgrade" }),
				Unit("heatray", "Vehicle", new[] { "heatrayupgrade" }, Array.Empty<string>()),
				Unit("ambiguous", "Vehicle", Array.Empty<string>(), new[] { "armoryupgrade" }),
				Unit("a1", "Vehicle", new[] { "armoryupgrade" }, Array.Empty<string>()),
				Unit("a2", "Vehicle", new[] { "armoryupgrade" }, Array.Empty<string>()),
				Unit("research", "Research", Array.Empty<string>(), new[] { "doctrine" }),
				Unit("doctrineA", "Research", new[] { "doctrine" }, Array.Empty<string>()),
			});

		[Test]
		public void ADeclaredReplacementWinsOverTheTokenCandidate()
		{
			var shares = Sample().HandOver(new Dictionary<string, int> { ["rifle"] = 5, ["ak47"] = 1 }, new HashSet<string> { "ak47" });
			Assert.That(shares["ak47"], Is.EqualTo(5), "the declared replacement takes the planned share");
		}

		[Test]
		public void ASingleTokenCandidateIsMapped()
		{
			var shares = Sample().HandOver(new Dictionary<string, int> { ["tesla"] = 4, ["heatray"] = 1 }, new HashSet<string> { "heatray" });
			Assert.That(shares["heatray"], Is.EqualTo(4));
		}

		[Test]
		public void AmbiguousTokenWithoutADeclarationMapsToNothing()
		{
			var shares = Sample().HandOver(new Dictionary<string, int> { ["ambiguous"] = 3 }, new HashSet<string> { "a1", "a2" });
			Assert.That(shares.ContainsKey("a1"), Is.False);
			Assert.That(shares.ContainsKey("a2"), Is.False);
		}

		[Test]
		public void UpgradeQueuesAreOutOfScope()
		{
			var shares = Sample().HandOver(new Dictionary<string, int> { ["research"] = 2 }, new HashSet<string> { "doctrineA" });
			Assert.That(shares.ContainsKey("doctrineA"), Is.False);
		}

		[Test]
		public void HandOverGivesTheReplacementTheLargerShare()
		{
			var shares = Sample().HandOver(new Dictionary<string, int> { ["rifle"] = 5, ["ak47"] = 2 }, new HashSet<string> { "ak47" });
			Assert.That(shares["ak47"], Is.EqualTo(5));
		}

		[Test]
		public void HandOverLeavesABuildablePlannedTypeAlone()
		{
			var shares = Sample().HandOver(new Dictionary<string, int> { ["rifle"] = 5 }, new HashSet<string> { "rifle", "ak47" });
			Assert.That(shares.ContainsKey("ak47"), Is.False);
			Assert.That(shares["rifle"], Is.EqualTo(5));
		}

		[Test]
		public void HandOverWithoutABuildableReplacementChangesNothing()
		{
			var shares = Sample().HandOver(new Dictionary<string, int> { ["rifle"] = 5 }, new HashSet<string>());
			Assert.That(shares, Is.EqualTo(new Dictionary<string, int> { ["rifle"] = 5 }));
		}

		[Test]
		public void HandOverDoesNotChangeItsInput()
		{
			var input = new Dictionary<string, int> { ["rifle"] = 5, ["ak47"] = 1 };
			Sample().HandOver(input, new HashSet<string> { "ak47" });
			Assert.That(input["ak47"], Is.EqualTo(1));
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file));

		[Test]
		public void RollPlansKeepOrderAndReadAvailabilityAgain()
		{
			var map = Sample();
			var plans = map.MappedPlans(new[] { "tesla", "ambiguous", "unlisted", "rifle" });
			Assert.That(plans, Is.EqualTo(new[] { "tesla", "rifle" }));
			var available = new HashSet<string>(StringComparer.Ordinal) { "heatray" };
			Assert.That(map.FirstBuildableReplacement(plans[0], available), Is.EqualTo("heatray"));
			available.Clear();
			available.Add("ak47");
			Assert.That(map.FirstBuildableReplacement(plans[0], available), Is.Null);
			Assert.That(map.FirstBuildableReplacement(plans[1], available), Is.EqualTo("ak47"));
		}

		[Test]
		public void AFirstBuildableReplacementIsTheMappedTargetOnly()
		{
			var map = Sample();
			Assert.That(map.FirstBuildableReplacement("tesla", new HashSet<string> { "heatray" }), Is.EqualTo("heatray"));
			Assert.That(map.FirstBuildableReplacement("tesla", new HashSet<string> { "tesla", "heatray" }), Is.Null, "a buildable type is not handed over");
			Assert.That(map.FirstBuildableReplacement("tesla", new HashSet<string>()), Is.Null, "no buildable replacement");
			Assert.That(map.FirstBuildableReplacement("ambiguous", new HashSet<string> { "a1", "a2" }), Is.Null, "an unmapped type has no replacement");
		}

		[Test]
		public void TheUnitRollTakesTheHandOverAsAFraction()
		{
			var text = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(text, Does.Contain("var handed = RollHandOver(queue, table);"));
			Assert.That(text, Does.Contain("fractions[i] = Math.Max(fractions[i], handOverShare);"));
		}
	}
}
