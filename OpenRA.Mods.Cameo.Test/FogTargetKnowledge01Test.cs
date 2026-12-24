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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// R16-04 (fog-honest rule): the order target is read three-state. The differential tests feed the SAME sight and memory with a hidden actor that is alive, destroyed or
	/// captured: the answer must not change. Live flags count only while the actor is in sight.
	/// </summary>
	[TestFixture]
	public class FogTargetKnowledge01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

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

		[TestCase(FrozenKnowledge.ValidEnemy)]
		[TestCase(FrozenKnowledge.Invalid)]
		[TestCase(FrozenKnowledge.ValidNotEnemy)]
		[TestCase(FrozenKnowledge.None)]
		public void HiddenDestructionOrCaptureChangesNothing(FrozenKnowledge memory)
		{
			// Out of sight: the live actor may be alive (liveGone false) or destroyed / captured by an ally (liveGone true). The bot cannot tell, so the answer is the same.
			var hiddenAlive = TargetKnowledgeRules.Classify(false, false, memory);
			var hiddenDestroyed = TargetKnowledgeRules.Classify(false, true, memory);
			Assert.That(hiddenDestroyed, Is.EqualTo(hiddenAlive), "hidden destruction or capture leaked into the read (memory " + memory + ")");
		}

		[Test]
		public void ARememberedEnemyBuildingStaysUntilSeenGone()
		{
			Assert.That(TargetKnowledgeRules.Classify(false, true, FrozenKnowledge.ValidEnemy), Is.EqualTo(TargetKnowledge.KnownPresent), "destroyed in the fog: still the objective");
			Assert.That(TargetKnowledgeRules.OrderTargetGone(TargetKnowledge.KnownPresent), Is.False);
		}

		[Test]
		public void SeenGoneIsGoneAndSeenStandingIsPresent()
		{
			Assert.That(TargetKnowledgeRules.Classify(true, true, FrozenKnowledge.ValidEnemy), Is.EqualTo(TargetKnowledge.KnownGone), "in sight and captured or dead beats the old memory");
			Assert.That(TargetKnowledgeRules.Classify(true, false, FrozenKnowledge.None), Is.EqualTo(TargetKnowledge.KnownPresent));
			Assert.That(TargetKnowledgeRules.Classify(false, false, FrozenKnowledge.Invalid), Is.EqualTo(TargetKnowledge.KnownGone), "the layer saw it vanish");
			Assert.That(TargetKnowledgeRules.Classify(false, false, FrozenKnowledge.ValidNotEnemy), Is.EqualTo(TargetKnowledge.KnownGone), "remembered as no longer an enemy's");
		}

		[Test]
		public void UnknownHoldsNothingAndEndsTheHoldLikeTheOldUnresolvedId()
		{
			Assert.That(TargetKnowledgeRules.Classify(false, false, FrozenKnowledge.None), Is.EqualTo(TargetKnowledge.Unknown));
			Assert.That(TargetKnowledgeRules.OrderTargetGone(TargetKnowledge.Unknown), Is.True, "no memory = no objective to keep (exit; no permanent hold)");
			Assert.That(TargetKnowledgeRules.OrderTargetGone(TargetKnowledge.KnownGone), Is.True);
		}

		[Test]
		public void TheWiringReadsLiveFlagsOnlyWhenTheActorIsInSight()
		{
			var pipe = RepoFile(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");
			var gone = Between(pipe, "bool ArmyOrderTargetGone(TeamLeadOrder order)", "R16-04 (fog-honest): the three-state read");
			Assert.That(gone, Does.Not.Contain("IsDead"), "no live read in the order-gone test itself");
			Assert.That(gone, Does.Contain("TargetKnowledgeRules.OrderTargetGone(ArmyOrderTargetKnowledge(id))"));

			var read = Between(pipe, "TargetKnowledge ArmyOrderTargetKnowledge(uint id)", "/// <summary>A pushed squad takes the order's current target.");
			Assert.That(read, Does.Contain("var seenNow = actor != null && actor.CanBeViewedByPlayer(Player);"));
			Assert.That(read, Does.Contain("var liveGone = seenNow && (actor.IsDead || !actor.IsInWorld || actor.Owner == null || !TeamLeadFocusEnemy(actor.Owner));"), "the live flags sit behind seenNow");
			Assert.That(read, Does.Contain("if (!seenNow)"), "the frozen layer answers only out of sight");
			Assert.That(read.IndexOf("actor.IsDead", StringComparison.Ordinal), Is.GreaterThan(read.IndexOf("var seenNow", StringComparison.Ordinal)));
		}
	}
}
