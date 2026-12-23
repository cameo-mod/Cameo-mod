#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Frozen;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN-ENEMY-END-01: a learning record written at game over must keep the enemies, who are all decided by then.
	[TestFixture]
	public class LearnEnemyEnd01Test
	{
		static void Set(object target, string field, object value) =>
			target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public).SetValue(target, value);

		static FactionInfo Faction(string name, params string[] members)
		{
			var info = new FactionInfo();
			Set(info, "InternalName", name);
			Set(info, "RandomFactionMembers", members.ToFrozenSet());
			return info;
		}

		// shown null = the lobby shows the faction the player got.
		static OpenRA.Player Seat(string mask, string faction, bool bot = true, FactionInfo shown = null)
		{
			var p = (OpenRA.Player)RuntimeHelpers.GetUninitializedObject(typeof(OpenRA.Player));
			Set(p, "IsBot", bot);
			Set(p, "Faction", Faction(faction));
			Set(p, "DisplayFaction", shown ?? Faction(faction));
			p.PlayerMask = new LongBitSet<PlayerBitMask>(mask);
			return p;
		}

		static void Enemies(OpenRA.Player viewer, params string[] masks) => viewer.EnemyPlayersMask = new LongBitSet<PlayerBitMask>(masks);

		static string[] Recorded(OpenRA.Player viewer, params OpenRA.Player[] players) =>
			LearnAllBotModule.StanceEnemyFactionsOf(players, viewer, LearnAllBotModule.RecordFactionOf);

		[Test]
		public void ADecidedGameKeepsEveryEnemy()
		{
			var viewer = Seat("lee.a", "gdi");
			var first = Seat("lee.b", "nod");
			var second = Seat("lee.c", "soviet");
			Enemies(viewer, "lee.b", "lee.c");
			viewer.WinState = WinState.Won;
			first.WinState = WinState.Lost;
			second.WinState = WinState.Lost;

			Assert.That(viewer.RelationshipWith(first), Is.EqualTo(PlayerRelationship.Ally), "why the decision list cannot be used at game over");
			Assert.That(Recorded(viewer, viewer, first, second), Is.EqualTo(new[] { "nod", "soviet" }));
		}

		[Test]
		public void APlayerDefeatedEarlyStaysInTheList()
		{
			var viewer = Seat("lee.a", "gdi");
			var gone = Seat("lee.b", "nod");
			var playing = Seat("lee.c", "soviet");
			Enemies(viewer, "lee.b", "lee.c");
			gone.WinState = WinState.Lost;

			Assert.That(Recorded(viewer, viewer, gone, playing), Is.EqualTo(new[] { "nod", "soviet" }));
		}

		[Test]
		public void AlliesAndNonCombatantsAreLeftOut()
		{
			var viewer = Seat("lee.a", "gdi");
			var ally = Seat("lee.d", "gdi");
			var creeps = Seat("lee.e", "creeps");
			var enemy = Seat("lee.b", "nod");
			Set(creeps, "NonCombatant", true);
			Enemies(viewer, "lee.b", "lee.e");

			Assert.That(Recorded(viewer, viewer, ally, creeps, enemy), Is.EqualTo(new[] { "nod" }));
		}

		[Test]
		public void ABotIsRecordedWithTheFactionItGot()
		{
			var picker = Faction("any", "nod", "soviet");
			var bot = Seat("lee.b", "nod", shown: picker);
			var human = Seat("lee.c", "soviet", bot: false, shown: picker);

			Assert.That(BotFactionView.PublicFactionOf(bot), Is.Empty, "the public view is unchanged");
			Assert.That(LearnAllBotModule.RecordFactionOf(bot), Is.EqualTo("nod"));
			Assert.That(LearnAllBotModule.RecordFactionOf(human), Is.Empty, "a human keeps the public name");
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheRecordPathIsSeparateFromTheDecisionPath()
		{
			var module = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.cs");
			var start = module.IndexOf("public LearnSeatContext SeatContext()", StringComparison.Ordinal);
			var seat = module.Substring(start, module.IndexOf("public void ObserveMainTarget()", start, StringComparison.Ordinal) - start);
			Assert.That(seat, Does.Contain("StanceEnemyFactionsOf(world.Players, player, RecordFactionOf)").And.Not.Contain("Refresh()"));
			Assert.That(module, Does.Contain("if (target == null || target.WinState != WinState.Undefined)\n\t\t\t\treturn;"),
				"a decided target does not overwrite the reading of the game");
			Assert.That(module, Does.Contain("player.RelationshipWith(p) == PlayerRelationship.Enemy"), "the decision list is unchanged");

			var rmap = RepoFile("OpenRA.Mods.Cameo.Dev/RmapLogWriterDev.cs");
			Assert.That(rmap, Does.Contain("if (!a.Owner.EnemyPlayersMask.Overlaps(seat.Player.PlayerMask))").And.Not.Contain("RelationshipWith("));
		}
	}
}
