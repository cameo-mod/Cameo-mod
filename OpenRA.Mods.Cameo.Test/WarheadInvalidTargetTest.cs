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
	// WARHEAD-INVALID-TARGET-01: an earlier warhead of the same shot removes the target, and the next one must not ask for its position.
	[TestFixture]
	public sealed class WarheadInvalidTargetTest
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

			// Each returns before it touches the world, the source actor or the settings; none exists here.
			var warheads = new IWarhead[]
			{
				new Warheads.ShakeScreenWarhead(),
				new Warheads.ChangeOwnerWarhead(),
				new OpenRA.Mods.CA.Warheads.ChangeOwnerToNeutralWarhead(),
				new Warheads.HeatDistortionWarhead(),
				new Warheads.ShockwaveWarhead(),
				new Warheads.NuclearFlashEffectWarhead()
			};

			var args = new WarheadArgs();
			foreach (var warhead in warheads)
				Assert.DoesNotThrow(() => warhead.DoImpact(target, args), warhead.GetType().Name);
		}
	}
}
