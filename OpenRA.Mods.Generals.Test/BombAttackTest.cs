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
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>A Helix with a bunker has two attack traits: its own and the one its riders shoot with. Asking for the one attack trait ended
	/// the game when the helicopter was created; the bombs belong to the helicopter's own.</summary>
	[TestFixture]
	public sealed class BombAttackTest
	{
		static readonly Func<string, bool> Flies = a => a == "aircraft";

		[Test]
		public void TheHelicoptersOwnAttackIsTakenWhereverItStands()
		{
			Assert.That(GeneralsBombAbility.Own(new[] { "opentopped", "aircraft" }, Flies), Is.EqualTo("aircraft"));
			Assert.That(GeneralsBombAbility.Own(new[] { "aircraft", "opentopped" }, Flies), Is.EqualTo("aircraft"));
		}

		[Test]
		public void AnActorWithOneAttackKeepsIt()
		{
			Assert.That(GeneralsBombAbility.Own(new[] { "frontal" }, Flies), Is.EqualTo("frontal"));
		}
	}
}
