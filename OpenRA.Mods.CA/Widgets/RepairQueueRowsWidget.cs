#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using OpenRA.Widgets;

namespace OpenRA.Mods.CA.Widgets
{
	// REPAIR-QUEUE-HUMAN-01 (P3): the content of a scroll panel, as high as the whole queue, with only a few row widgets in it.
	// Arrange puts them where the panel is scrolled to. It runs after the panel has moved its content and before the rows are drawn.
	public class RepairQueueRowsWidget : Widget
	{
		public Action Arrange = () => { };

		public RepairQueueRowsWidget() { IgnoreMouseOver = true; }

		public override void Draw() { Arrange(); }

		public override string GetCursor(int2 pos) { return null; }
	}
}
