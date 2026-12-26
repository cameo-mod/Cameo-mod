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
	/// <summary>With the classic mouse style the selection is cleared when a picker opens: the copy taken before that still takes the order.</summary>
	[TestFixture]
	public sealed class PickerGroupTest
	{
		static readonly string[] Three = { "a", "b", "c" };
		static readonly string[] Cleared = System.Array.Empty<string>();

		[Test]
		public void TheSelectionIsCopiedWhenThePickerOpens()
		{
			Assert.That(GeneralsPickerGroup.Copy(Three, null), Is.EqualTo(Three));
		}

		[Test]
		public void AClearedSelectionLeavesTheCopyToAct()
		{
			var copied = GeneralsPickerGroup.Copy(Three, null);
			Assert.That(GeneralsPickerGroup.Chosen(Cleared, copied), Is.EqualTo(Three));
		}

		[Test]
		public void APickerOpenedOverAnOpenOneKeepsItsCopy()
		{
			// one deploy command over three units opens the picker three times; the first open clears the selection
			var first = GeneralsPickerGroup.Copy(Three, null);
			var second = GeneralsPickerGroup.Copy(Cleared, first);
			var third = GeneralsPickerGroup.Copy(Cleared, second);
			Assert.That(third, Is.EqualTo(Three));
		}

		[Test]
		public void ASelectionThatStandsWins()
		{
			var now = new[] { "d" };
			Assert.That(GeneralsPickerGroup.Chosen(now, Three), Is.EqualTo(now));
			Assert.That(GeneralsPickerGroup.Copy(now, Three), Is.EqualTo(now));
		}

		[Test]
		public void NothingSelectedAndNothingOpenIsNobody()
		{
			Assert.That(GeneralsPickerGroup.Copy(Cleared, null), Is.Empty);
		}
	}
}
