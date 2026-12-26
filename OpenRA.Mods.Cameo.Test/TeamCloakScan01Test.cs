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
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF_LATE_11 (TEAM-CLOAK-SCAN-01): the team pass answers "who sees this cloaked enemy" from one detector list per pass. The old answer (the engine's Cloak.IsVisible, one walk over all
	// detectors per enemy and member) and the new one are compared on the same made-up field. No World fixture exists for the board, so its wiring is pinned from source text.
	[TestFixture]
	public sealed class TeamCloakScan01Test
	{
		const string BoardFile = "mods/Cameo/Traits/BotModules/BotTeamObservation.cs";
		const int Members = 6;

		static readonly BitSet<DetectionType> Stealth = new("Cloak");
		static readonly BitSet<DetectionType> Thief = new("Thief");
		static readonly BitSet<DetectionType> Both = new("Cloak", "Thief");

		readonly record struct Detector(bool InWorld, bool Disabled, WPos Pos, WDist InfoRange, BitSet<DetectionType> Types, int Owner)
		{
			// DetectCloaked.Range: a disabled trait has range 0.
			public WDist Range => Disabled ? WDist.Zero : InfoRange;
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		// Owners 0..5 are the members (one team); 6..8 are their enemies; 9 is a player allied with members 0 and 1 only.
		static bool Allied(int owner, int member) => owner < Members || (owner == 9 && member < 2);

		static ulong AlliesOf(int owner)
		{
			var mask = 0UL;
			for (var m = 0; m < Members; m++)
				if (Allied(owner, m))
					mask |= 1UL << m;

			return mask;
		}

		// The engine's Cloak.IsVisible for a closed cloak, term for term, on plain records.
		static bool OldRule(List<Detector> field, WPos pos, BitSet<DetectionType> types, int owner, int viewer)
		{
			if (Allied(owner, viewer))
				return true;

			foreach (var d in field)
			{
				if (!types.Overlaps(d.Types))
					continue;

				if (!d.InWorld || !Allied(d.Owner, viewer))
					continue;

				if ((pos - d.Pos).LengthSquared <= d.Range.LengthSquared)
					return true;
			}

			return false;
		}

		static CloakDetectorList ListOf(List<Detector> field)
		{
			var list = new CloakDetectorList();
			foreach (var d in field)
				list.Add(d.InWorld, d.Pos, d.Range.LengthSquared, d.Types, AlliesOf(d.Owner));

			return list;
		}

		static void AssertSame(List<Detector> field, WPos pos, BitSet<DetectionType> types, int owner, ulong wanted, string what)
		{
			var expected = 0UL;
			for (var m = 0; m < Members; m++)
				if ((wanted & (1UL << m)) != 0 && OldRule(field, pos, types, owner, m))
					expected |= 1UL << m;

			Assert.That(ListOf(field).SeenBy(pos, types, AlliesOf(owner), wanted), Is.EqualTo(expected), what);
		}

		[Test]
		public void OldAndNewAnswersAreTheSameOnAMadeUpField()
		{
			var random = new Random(1225);
			var types = new[] { Stealth, Thief, Both };
			var field = new List<Detector>();
			for (var i = 0; i < 160; i++)
				field.Add(new Detector(random.Next(5) != 0, random.Next(6) == 0, new WPos(random.Next(24) * 1024, random.Next(24) * 1024, random.Next(3) * 512),
					new WDist(random.Next(1, 7) * 1024), types[random.Next(3)], random.Next(10)));

			var seen = 0;
			var hidden = 0;
			for (var i = 0; i < 3000; i++)
			{
				var pos = new WPos(random.Next(40) * 1024, random.Next(40) * 1024, random.Next(3) * 512);
				var kind = types[random.Next(3)];
				var owner = random.Next(6, 10);
				var wanted = (ulong)random.Next(1, 1 << Members);
				AssertSame(field, pos, kind, owner, wanted, $"case {i}");

				if (ListOf(field).SeenBy(pos, kind, AlliesOf(owner), wanted) == 0)
					hidden++;
				else
					seen++;
			}

			Assert.That(seen, Is.GreaterThan(100), "the field must hold detected cases");
			Assert.That(hidden, Is.GreaterThan(100), "and undetected ones");
		}

		[Test]
		public void TheEdgeCasesAreTheEngines()
		{
			const ulong All = (1UL << Members) - 1;
			var at = new WPos(10240, 10240, 0);
			var edge = new WPos(10240 + 5120, 10240, 0);
			var beyond = new WPos(10240 + 5121, 10240, 0);
			var near = new Detector(true, false, at, new WDist(5120), Stealth, 0);

			ulong Seen(Detector d, WPos pos, BitSet<DetectionType> types, int owner)
			{
				var field = new List<Detector> { d };
				AssertSame(field, pos, types, owner, All, d.ToString());
				return ListOf(field).SeenBy(pos, types, AlliesOf(owner), All);
			}

			Assert.That(Seen(near, edge, Stealth, 6), Is.EqualTo(All), "exactly at the range: seen, by the detector's whole team");
			Assert.That(Seen(near, beyond, Stealth, 6), Is.Zero, "one unit further: not seen");
			Assert.That(Seen(near with { InWorld = false }, at, Stealth, 6), Is.Zero, "a dead or removed detector sees nothing");
			Assert.That(Seen(near with { Disabled = true }, edge, Stealth, 6), Is.Zero, "a disabled detector has range 0");
			Assert.That(Seen(near with { Disabled = true }, at, Stealth, 6), Is.EqualTo(All), "range 0 still holds the same spot, as in the engine");
			Assert.That(Seen(near, at, Thief, 6), Is.Zero, "no shared detection type");
			Assert.That(Seen(near, at, Both, 6), Is.EqualTo(All), "one shared type is enough");
			Assert.That(Seen(near with { Owner = 7 }, at, Stealth, 6), Is.Zero, "an enemy's detector does not help");
			Assert.That(Seen(near with { Owner = 9 }, at, Stealth, 6), Is.EqualTo(3UL), "an ally of two members helps those two");
			Assert.That(Seen(near, beyond, Stealth, 9), Is.EqualTo(3UL), "the cloak's owner is allied with those two: open for them without a detector");
		}

		[Test]
		public void OnlyAskedMembersAreAnsweredAndTheListEmpties()
		{
			var list = ListOf(new List<Detector> { new(true, false, WPos.Zero, new WDist(1024), Stealth, 0), new(false, false, WPos.Zero, new WDist(1024), Stealth, 0) });
			Assert.That(list.Count, Is.EqualTo(1), "a detector outside the world is not listed");
			Assert.That(list.SeenBy(WPos.Zero, Stealth, 0, 0b101UL), Is.EqualTo(0b101UL));
			Assert.That(list.SeenBy(WPos.Zero, Stealth, 0, 0UL), Is.Zero);
			list.Clear();
			Assert.That(list.Count, Is.Zero);
			Assert.That(list.SeenBy(WPos.Zero, Stealth, 0, 0b101UL), Is.Zero);
		}

		[Test]
		public void TheEngineRuleThisMirrorsIsUnchanged()
		{
			// If the engine's rule changes, this fails and CloakDetectorList has to follow it.
			var cloak = Source("engine/Cloak.cs");
			var start = cloak.IndexOf("public bool IsVisible(Actor self, Player viewer)", StringComparison.Ordinal);
			var end = cloak.IndexOf("// Render-only equivalent of IsVisible.", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			Assert.That(end, Is.GreaterThan(start));
			var rule = cloak.Substring(start, end - start);
			Assert.That(rule, Does.Contain("if (!Cloaked || self.Owner.IsAlliedWith(viewer))\n\t\t\t\treturn true;"));
			Assert.That(rule, Does.Contain("if (Info.CanBeForcedUncloak && forceUncloakManager != null"));
			Assert.That(rule, Does.Contain("foreach (var a in self.World.ActorsWithTrait<DetectCloaked>())"));
			Assert.That(rule, Does.Contain("if (!types.Overlaps(a.Trait.Info.DetectionTypes))\n\t\t\t\t\tcontinue;"));
			Assert.That(rule, Does.Contain("if (!a.Actor.IsInWorld || !a.Actor.Owner.IsAlliedWith(viewer))\n\t\t\t\t\tcontinue;"));
			Assert.That(rule, Does.Contain("if ((pos - a.Actor.CenterPosition).LengthSquared <= a.Trait.Range.LengthSquared)\n\t\t\t\t\treturn true;"));
			Assert.That(Count(rule, "return "), Is.EqualTo(5), "render, open or allied, forced open, detected, not detected: no further way out");
		}

		[Test]
		public void ThePassListsTheDetectorsOnceAndKeepsNoneOfThem()
		{
			var board = Source(BoardFile);
			Assert.That(Count(board, "world.ActorsWithTrait<DetectCloaked>()"), Is.EqualTo(1));
			Assert.That(board, Does.Contain("if (!detectorsListed)\n\t\t\t\t\tListDetectors(world);"), "built by the first cloaked enemy in sight, once per pass");
			Assert.That(board, Does.Contain("detectors.Clear();\n\t\t\talliedMembers.Clear();\n\t\t\tdetectorsListed = false;"), "nothing is kept across ticks");
			Assert.That(board, Does.Contain("if (m is not Cloak cloak || cloak.Info.CanBeForcedUncloak)\n\t\t\t\t\treturn null;"), "any other modifier: the full engine call decides");
			Assert.That(board, Does.Contain("var ownCloakTest = !world.IsRenderTick;"));
			Assert.That(Count(board, "core.Add(a.ActorID, a, mask);"), Is.EqualTo(1), "one feed in candidate order: the order of the list is unchanged");
			Assert.That(board, Does.Contain(" cloaked={cloakedSeen} detectors={detectorCount}"), "the two counts the late slow-down was missing");
		}
	}
}
