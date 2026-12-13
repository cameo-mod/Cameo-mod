#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING. If not, see <http://www.gnu.org/licenses/>.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA;

namespace OpenRA.Mods.Cameo.Test
{
	// BOTRNG-SALT-01: the per-player salt must be stable and distinct per bot. The old salt was the
	// player's index in World.Players, which is -1 for a Player constructed before SetPlayers
	// (GarrisonDefenseBotModule's constructor draws from BotRng), so every bot got index 0 and one
	// memoized seed. The salt is now the FNV-1a hash of the player's InternalName.
	[TestFixture]
	public class BotRngSaltTest
	{
		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void SamePlayerSameNameGetsSameSaltAndBaseSeed()
		{
			const int LobbySeed = 0x5EED;
			var first = BotRng.PlayerSalt("Multi0");
			var again = BotRng.PlayerSalt("Multi0");

			Assert.That(again, Is.EqualTo(first), "the salt is a pure function of the InternalName");
			Assert.That(BotRng.PlayerSeed(LobbySeed, again), Is.EqualTo(BotRng.PlayerSeed(LobbySeed, first)),
				"the same player with the same lobby seed gets the same base seed");
		}

		[Test]
		public void TwoPlayersInOneLobbyGetDifferentBaseSeeds()
		{
			const int LobbySeed = 0x5EED;
			var zero = BotRng.PlayerSeed(LobbySeed, BotRng.PlayerSalt("Multi0"));
			var one = BotRng.PlayerSeed(LobbySeed, BotRng.PlayerSalt("Multi1"));

			Assert.That(zero, Is.Not.EqualTo(one), "two bot players in one lobby must not share a base seed");
		}

		[Test]
		public void SaltIsTheFnv1aHashOfTheInternalName()
		{
			// Published FNV-1a 32-bit vectors (also pinned in BotRngTest).
			Assert.That(BotRng.PlayerSalt("a"), Is.EqualTo(unchecked((int)0xE40C292Cu)));
			Assert.That(BotRng.PlayerSalt("foobar"), Is.EqualTo(unchecked((int)0xBF9CF968u)));
		}

		[Test]
		public void EmptyOrNullInternalNameFailsLoud()
		{
			Assert.That(() => BotRng.PlayerSalt(string.Empty), Throws.InstanceOf<InvalidOperationException>(),
				"no stable salt: refuse to memoize a shared seed");
			Assert.That(() => BotRng.PlayerSalt(null), Throws.InstanceOf<InvalidOperationException>());
		}

		[Test]
		public void ProductionSeedUsesInternalNameNotTheWorldPlayersIndex()
		{
			var body = Source("mods/CA/BotRng.cs");

			Assert.That(body, Does.Contain("PlayerSalt(p.InternalName)"),
				"the Player overload must seed from the stable InternalName");
			Assert.That(body, Does.Not.Contain("IndexOf(p.World.Players"),
				"the World.Players index is -1 before SetPlayers (BOTRNG-SALT-01)");
		}
	}
}
