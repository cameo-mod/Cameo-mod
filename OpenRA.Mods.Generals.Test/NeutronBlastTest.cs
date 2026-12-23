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
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Zero Hour's neutron shell spares nobody, the firer's own vehicles included; other weapons of this warhead still spare them.</summary>
	[TestFixture]
	public sealed class NeutronBlastTest
	{
		[TestCase(true, false, true)]
		[TestCase(true, true, false)]
		[TestCase(false, false, false)]
		[TestCase(false, true, false)]
		public void OwnActorsAreSparedUnlessTheWeaponSaysOtherwise(bool own, bool affectOwn, bool spared)
		{
			Assert.That(GeneralsChangeOwnerToNeutralWarhead.Spares(own, affectOwn), Is.EqualTo(spared));
		}
	}
}
