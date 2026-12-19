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
using System.Linq;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Widgets;

namespace OpenRA.Mods.CA.Widgets.Logic
{
	public class ProductionTabsLogicCA : ChromeLogic
	{
		readonly ProductionTabsCAWidget tabs;
		readonly World world;
		readonly ProductionPaletteWidget palette;
		readonly Action<int, int> updateBackground;
		readonly SubscriptionCleanup subscriptions;

		void SetupProductionGroupButton(ProductionTypeButtonWidget button)
		{
			if (button == null)
				return;

			Action<bool> selectTab = reverse =>
			{
				if (tabs.QueueGroup == button.ProductionGroup)
					tabs.SelectNextTab(reverse);
				else
					tabs.QueueGroup = button.ProductionGroup;

				tabs.PickUpCompletedBuilding();
			};

			button.IsDisabled = () => !tabs.Groups[button.ProductionGroup].Tabs.Any(t => t.Queue.BuildableItems().Any() || t.Queue.AlwaysVisible);
			button.OnMouseUp = mi => selectTab(mi.Modifiers.HasModifier(Modifiers.Shift));
			button.OnKeyPress = e => selectTab(e.Modifiers.HasModifier(Modifiers.Shift));
			button.IsHighlighted = () => tabs.QueueGroup == button.ProductionGroup;

			var chromeName = button.ProductionGroup.ToLowerInvariant();
			var icon = button.Get<ImageWidget>("ICON");
			icon.GetImageName = () => button.IsDisabled() ? chromeName + "-disabled" :
				tabs.Groups[button.ProductionGroup].Alert ? chromeName + "-alert" : chromeName;
		}

		[ObjectCreator.UseCtor]
		public ProductionTabsLogicCA(Widget widget, World world)
		{
			this.world = world;
			tabs = widget.Get<ProductionTabsCAWidget>("PRODUCTION_TABS");
			world.ActorAdded += tabs.ActorChanged;
			world.ActorRemoved += tabs.ActorChanged;
			subscriptions = new SubscriptionCleanup(UnregisterEvents);
			Game.BeforeGameStart += subscriptions.Dispose;

			var typesContainer = Ui.Root.Get(tabs.TypesContainer);
			foreach (var i in typesContainer.Children)
				SetupProductionGroupButton(i as ProductionTypeButtonWidget);

			var background = Ui.Root.GetOrNull(tabs.BackgroundContainer);
			if (background != null)
			{
				var productionPalette = tabs.Parent.Get<ProductionPaletteWidget>(tabs.PaletteWidget);
				palette = productionPalette;
				var icontemplate = background.Get("ICON_TEMPLATE");

				updateBackground = (oldCount, newCount) =>
				{
					background.RemoveChildren();

					for (var i = 0; i < newCount; i++)
					{
						var x = i % productionPalette.Columns;
						var y = i / productionPalette.Columns;

						var bg = icontemplate.Clone();
						bg.Bounds.X = productionPalette.IconSize.X * x;
						bg.Bounds.Y = productionPalette.IconSize.Y * y;
						background.AddChild(bg);
					}
				};

				palette.OnIconCountChanged += updateBackground;

				// Set the initial palette state
				updateBackground(0, 0);
			}
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
				subscriptions.Dispose();

			base.Dispose(disposing);
		}

		internal sealed class SubscriptionCleanup(Action unsubscribe) : IDisposable
		{
			Action pending = unsubscribe;

			public void Dispose()
			{
				var cleanup = pending;
				pending = null;
				cleanup?.Invoke();
			}
		}

		void UnregisterEvents()
		{
			Game.BeforeGameStart -= subscriptions.Dispose;
			if (palette != null)
				palette.OnIconCountChanged -= updateBackground;
			world.ActorAdded -= tabs.ActorChanged;
			world.ActorRemoved -= tabs.ActorChanged;
		}
	}
}
