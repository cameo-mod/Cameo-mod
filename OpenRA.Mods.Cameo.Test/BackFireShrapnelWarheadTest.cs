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

using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class BackFireShrapnelWarheadTest
	{
		[Test]
		public void TargetRemovedByEarlierWarheadDoesNotCrash()
		{
			var victim = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			typeof(Actor).GetProperty(nameof(Actor.IsInWorld)).SetValue(victim, true);
			var target = Target.FromActor(victim);
			Assert.That(target.Type, Is.EqualTo(TargetType.Actor));

			typeof(Actor).GetProperty(nameof(Actor.IsInWorld)).SetValue(victim, false);
			Assert.That(target.Type, Is.EqualTo(TargetType.Invalid));

			var warhead = new Warheads.BackFireShrapnelWarhead();
			var args = new WarheadArgs();
			Assert.DoesNotThrow(() => warhead.DoImpact(target, args));
		}
	}
}
