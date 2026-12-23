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
	/// <summary>Retail makeAssistanceRequest: who a firing Patriot may ask.</summary>
	[TestFixture]
	public sealed class AssistRulesTest
	{
		[Test]
		public void AnOwnBatteryOfTheSameKindInRangeIsAsked()
		{
			Assert.That(AssistRules.MayAsk(false, true, true, 6826, 6826), Is.True);
		}

		[TestCase(true, true, true, 100, TestName = "NeverItself")]
		[TestCase(false, false, true, 100, TestName = "NotAnotherPlayers")]
		[TestCase(false, true, false, 100, TestName = "NotAnotherKindOfPatriot")]
		[TestCase(false, true, true, 6827, TestName = "NotBeyondTheRequestRange")]
		public void OthersAreNot(bool itself, bool owner, bool kind, long distance)
		{
			Assert.That(AssistRules.MayAsk(itself, owner, kind, distance, 6826), Is.False);
		}
	}
}
