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
using OpenRA.Graphics;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.CA.Widgets.Logic
{
	// REPAIR-QUEUE-HUMAN-01 (P3): the list for one selected depot. The panel is visible only while there is a queue the viewer may see.
	// That is asked for every frame and not in Tick, so nothing of the old view is drawn after the viewer has changed.
	public class RepairQueuePanelLogic : ChromeLogic
	{
		readonly RepairQueueDisplay display;
		readonly WorldRenderer worldRenderer;
		readonly ScrollPanelWidget list;
		readonly RepairQueueRowsWidget rows;
		readonly int rowHeight;

		// What each row widget shows in this frame. null = nothing.
		readonly RepairQueueLine?[] lines;
		RepairQueueView view;
		Actor depot;

		[ObjectCreator.UseCtor]
		public RepairQueuePanelLogic(Widget widget, World world, WorldRenderer worldRenderer)
		{
			this.worldRenderer = worldRenderer;
			display = world.WorldActor.TraitOrDefault<RepairQueueDisplay>();

			var panel = Game.LoadWidget(world, "REPAIR_QUEUE_PANEL", widget, new WidgetArgs());
			panel.IsVisible = Look;
			panel.Get<LabelWidget>("TITLE").GetText = () => view != null ? display.TitleOf(view.Depot) : "";

			list = panel.Get<ScrollPanelWidget>("LIST");
			rows = list.Get<RepairQueueRowsWidget>("ROWS");
			var template = rows.Get("ROW");
			rowHeight = template.Bounds.Height;
			rows.RemoveChildren();

			lines = new RepairQueueLine?[RepairQueueShow.PoolSize(list.Bounds.Height, rowHeight)];
			for (var i = 0; i < lines.Length; i++)
				rows.AddChild(Row(template, i));

			rows.Arrange = Arrange;
		}

		// True if there is something to show now. Gives the list its height when the queue has changed.
		bool Look()
		{
			var now = display?.SelectedDepot(worldRenderer);
			if (now == view)
				return view != null;

			view = now;
			if (view == null)
				return false;

			rows.Bounds.Height = view.Count * rowHeight;
			list.Layout.AdjustChildren();
			if (view.Depot != depot)
				list.ScrollToTop();
			else if (list.ChildOrigin.Y - list.RenderOrigin.Y < Math.Min(0, list.Bounds.Height - list.ContentHeight))
				list.ScrollToBottom();

			depot = view.Depot;
			return true;
		}

		void Arrange()
		{
			if (view == null)
				return;

			var first = RepairQueueShow.FirstRow(list.RenderOrigin.Y - rows.RenderOrigin.Y, rowHeight, view.Count, lines.Length);
			for (var i = 0; i < lines.Length; i++)
			{
				var index = first + i;
				rows.Children[i].Bounds.Y = index * rowHeight;
				lines[i] = index < view.Count ? display.LineAt(view, index) : null;
			}
		}

		Widget Row(Widget template, int i)
		{
			var row = template.Clone();
			row.IsVisible = () => lines[i] != null;

			var place = new CachedTransform<int, string>(y => (y / rowHeight + 1).ToString());
			row.Get<LabelWidget>("PLACE").GetText = () => place.Update(row.Bounds.Y);

			var unit = row.Get<LabelWidget>("UNIT");
			var font = Game.Renderer.Fonts[unit.Font];
			var name = new CachedTransform<string, string>(n => WidgetUtils.TruncateText(n, unit.Bounds.Width, font));
			unit.GetText = () => name.Update(lines[i]?.Name ?? "");
			unit.GetColor = () => lines[i]?.Color ?? unit.TextColor;

			row.Get<LabelWidget>("STATUS").GetText = () => lines[i]?.Status ?? "";
			return row;
		}
	}
}
