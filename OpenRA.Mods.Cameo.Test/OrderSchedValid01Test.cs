#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// ORDER-SCHED-VALID-01: a ModularBot with a queue limit or a quotient of 0 or below fails at creation, and the per-tick order
	/// quotient is a ceiling written without the (count + quotient - 1) sum, which can overflow. Source pins: the checks sit in the
	/// constructor and the formula sits in DrainOrders.
	/// </summary>
	[TestFixture]
	public sealed class OrderSchedValid01Test
	{
		static string Bot() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/ModularBot.cs")).Replace("\r\n", "\n");

		[Test]
		public void CreationRejectsAQueueLimitOfZeroOrBelow()
		{
			Assert.That(Bot(), Does.Contain("if (info.MaxQueuedOrders <= 0)"));
			Assert.That(Bot(), Does.Contain("sets MaxQueuedOrders"));
		}

		[Test]
		public void CreationRejectsAQuotientOfZeroOrBelow()
		{
			Assert.That(Bot(), Does.Contain("if (info.MinOrderQuotientPerTick <= 0)"));
			Assert.That(Bot(), Does.Contain("sets MinOrderQuotientPerTick"));
		}

		[Test]
		public void TheQuotientIsAnOverflowSafeCeiling()
		{
			var text = Bot();
			Assert.That(text, Does.Contain("orders.Count / quotient + (orders.Count % quotient == 0 ? 0 : 1)"));
			Assert.That(text, Does.Not.Contain("(orders.Count + info.MinOrderQuotientPerTick - 1)"));
		}

		[Test]
		public void TheDefaultLimitAndQuotientPassTheCreationChecks()
		{
			var info = new ModularBotInfo();
			Assert.That(info.MaxQueuedOrders, Is.GreaterThan(0));
			Assert.That(info.MinOrderQuotientPerTick, Is.GreaterThan(0));
		}
	}
}
