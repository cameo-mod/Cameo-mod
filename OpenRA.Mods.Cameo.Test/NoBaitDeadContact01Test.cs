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
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class NoBaitDeadContact01Test
	{
		// An actor that only carries the two flags the liveness rule reads.
		static Actor Contact(bool inWorld, bool disposed)
		{
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			typeof(Actor).GetProperty(nameof(Actor.IsInWorld)).SetValue(actor, inWorld);
			typeof(Actor).GetProperty(nameof(Actor.Disposed)).SetValue(actor, disposed);
			return actor;
		}

		static BaitChase02 Chase(Actor rejected) =>
			new BaitChase02(new CPos(0, 0), new CPos(10, 0), Target.Invalid, 1) { Rejected = rejected };

		[TestCase(false, true)]
		[TestCase(true, true)]
		[TestCase(false, false)]
		public void ARejectedContactThatIsGoneIsForgotten(bool inWorld, bool disposed)
		{
			var chase = Chase(Contact(inWorld, disposed));
			Assert.That(SquadManagerBotModuleCA.BaitForgetGoneContact(chase), Is.True);
			Assert.That(chase.Rejected == null, Is.True);
		}

		[Test]
		public void ALivingRejectedContactIsKept()
		{
			var living = Contact(true, false);
			var chase = Chase(living);
			Assert.That(SquadManagerBotModuleCA.BaitForgetGoneContact(chase), Is.False);
			Assert.That(ReferenceEquals(chase.Rejected, living), Is.True);
		}

		[Test]
		public void TheRangeTestReadsNoTraitOfADestroyedEnemy()
		{
			Assert.That(SquadManagerBotModuleCA.BaitInRange(Contact(false, true), null), Is.False);
			Assert.That(SquadManagerBotModuleCA.BaitContactAlive(null), Is.False);
		}

		[Test]
		public void BothCallersTestLifeBeforeTheViewTest()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null);
			var code = File.ReadAllText(Path.Combine(dir.FullName,
				"OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.NoBaitChase.cs"));
			Assert.That(code, Does.Contain("if (BaitForgetGoneContact(chase) || !rejected.CanBeViewedByPlayer(Player))"));
			Assert.That(code, Does.Contain("if (!BaitContactAlive(target) || !target.CanBeViewedByPlayer(Player))"));
		}
	}
}
