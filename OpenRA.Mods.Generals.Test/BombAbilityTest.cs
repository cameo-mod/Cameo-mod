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

using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>The loaded bomb is the enabled one, wherever it stands in the list.</summary>
	[TestFixture]
	public sealed class BombAbilityTest
	{
		[TestCase(new[] { false }, 0)]
		[TestCase(new[] { true, false, true }, 1)]
		[TestCase(new[] { true, true, false }, 2)]
		[TestCase(new[] { true, true }, -1)]
		[TestCase(new bool[0], -1)]
		public void TheFirstEnabledArmamentIsLoaded(bool[] disabled, int expected)
		{
			Assert.That(GeneralsBombAbility.LoadedIndex(disabled), Is.EqualTo(expected));
		}
	}
}
