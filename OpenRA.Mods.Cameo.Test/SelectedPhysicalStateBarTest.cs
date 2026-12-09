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
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Primitives;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SelectedPhysicalStateBarTest
	{
		[TestCase(false, false, false, false, false, true)]
		[TestCase(false, false, true, false, false, true)]
		[TestCase(false, true, false, false, false, false)]
		[TestCase(false, true, true, false, false, true)]
		[TestCase(true, false, true, false, true, false)]
		[TestCase(false, false, false, true, false, false)]
		[TestCase(false, false, false, true, true, true)]
		public void ActiveMeterVisibilityIsIndependentOfSelectionByDefault(
			bool disabled, bool selectionOnly, bool selected, bool relaxed, bool showRelaxed, bool expected)
		{
			Assert.That(SelectedPhysicalStateBar.ShouldDisplay(disabled, selectionOnly, selected, relaxed, showRelaxed),
				Is.EqualTo(expected));
		}

		[TestCase(true, StatusBarsType.Standard, false, false, true)]
		[TestCase(true, StatusBarsType.Standard, true, false, false)]
		[TestCase(true, StatusBarsType.Standard, false, true, false)]
		[TestCase(true, StatusBarsType.DamageShow, false, false, false)]
		[TestCase(true, StatusBarsType.AlwaysShow, false, false, false)]
		[TestCase(false, StatusBarsType.Standard, false, false, false)]
		public void ExtraFallbackRunsOnlyWhenCommonWillNotDrawBars(
			bool regular, StatusBarsType mode, bool selected, bool rollover, bool expected)
		{
			Assert.That(OpenRA.Mods.Cameo.Traits.Render.SelectionDecorations.NeedsExtraFallback(
				regular, mode, selected, rollover), Is.EqualTo(expected));
		}

		[Test]
		public void LayeredBarsKeepDisplayFlagsWhenOffset()
		{
			var bars = new OpenRA.Mods.Cameo.Graphics.LayeredSelectionBarsRenderable(
				new WPos(0, 0, 0), null, Rectangle.Empty, true, true);
			var moved = (OpenRA.Mods.Cameo.Graphics.LayeredSelectionBarsRenderable)bars.OffsetBy(new WVec(1, 0, 0));

			Assert.That(moved.DisplayHealth, Is.True);
			Assert.That(moved.DisplayExtra, Is.True);
		}

		static string RepoFile(string relative)
		{
			var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return System.IO.File.ReadAllText(System.IO.Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheDecorationFallbackAllocatesNothingPerCall()
		{
			// STATUS-BARS-01 F1: RenderDecoration runs for every unselected actor every frame. It must be a plain method
			// (no iterator), and the bar list is built once per actor, never rebuilt per call.
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/Render/SelectionDecorations.cs");
			var start = src.IndexOf("IEnumerable<IRenderable> IDecoration.RenderDecoration", StringComparison.Ordinal);
			var end = src.IndexOf("protected override IEnumerable<IRenderable> RenderSelectionBars", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "RenderDecoration is present");
			Assert.That(end, Is.GreaterThan(start), "RenderDecoration comes before the bar renderer");

			var body = src.Substring(start, end - start);
			Assert.That(body, Does.Not.Contain("yield"), "no iterator on the per-frame path");
			var builds = body.Split("TraitsImplementing<ISelectionBar>").Length - 1;
			Assert.That(builds, Is.EqualTo(1), "the bar list is built in the one cached assignment, not per call");
			Assert.That(src, Does.Contain("selectionBars ??= self.TraitsImplementing<ISelectionBar>().ToArray();"), "the bar list is cached once per actor");
		}

		[TestCase(0, 0, 100, 0, true, 0f)]
		[TestCase(10, 0, 100, 0, true, 0.1f)]
		[TestCase(100, 0, 100, 0, true, 1f)]
		[TestCase(-10000, -20000, 20000, 0, false, 0.5f)]
		[TestCase(10000, -20000, 20000, 0, false, 0.5f)]
		[TestCase(int.MinValue, int.MinValue, int.MaxValue, 0, true, 0f)]
		[TestCase(int.MaxValue, int.MinValue, int.MaxValue, 0, true, 1f)]
		[TestCase(int.MinValue, int.MinValue, int.MaxValue, 0, false, 1f)]
		public void PhysicalStateMapsToExpectedBarValue(
			int value, int minValue, int maxValue, int relaxedValue, bool showAbsoluteValues, float expected)
		{
			Assert.That(
				SelectedPhysicalStateBar.BarValue(value, minValue, maxValue, relaxedValue, showAbsoluteValues),
				Is.EqualTo(expected));
		}
	}
}
