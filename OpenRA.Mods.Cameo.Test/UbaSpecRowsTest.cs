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

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// UBA-HARV-01 and UBA-SPEC-01 switch rows: registered, default off in code (the yaml arms genericbot).
	[TestFixture]
	public sealed class UbaSpecRowsTest
	{
		[Test]
		public void HarvesterRowIsRegisteredAndDefaultOffInCode()
		{
			Assert.That(AblationIds.HarvesterSingleOwner, Is.EqualTo("harvester_single_owner"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.HarvesterSingleOwner));
			Assert.That(new HarvesterBotModuleCAInfo().HarvesterSingleOwner, Is.False);
		}

		[Test]
		public void MinelayerRowIsRegisteredAndDefaultOffInCode()
		{
			Assert.That(AblationIds.MinelayerSingleOwner, Is.EqualTo("minelayer_single_owner"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.MinelayerSingleOwner));
			Assert.That(new ObservedMinelayerBotModuleInfo().MinelayerSingleOwner, Is.False);
			Assert.That(new ObservedMinelayerBotModuleInfo().MinelayerLeaseTicks, Is.EqualTo(1500));
		}
	}
}
