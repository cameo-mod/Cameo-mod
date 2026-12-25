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

using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Widgets;

namespace OpenRA.Mods.Generals.Widgets.Logic
{
	[Desc("Generals detonate button: stock's Demo_Command_TertiarySuicide (CommandButton.ini 4812-4821, NEED_UPGRADE) as an order of its own, not the deploy key.",
		"The root widget is shown only while a selected, locally owned actor has a ToggleConditionOnOrder with OrderName GeneralsDetonate that is not disabled (the rules gate it on",
		"the gladeathbomb condition). Button or hotkey issue the order to exactly those actors; the rules' KillsSelf then kills them with the suicide damage type so the pack fires.")]
	public class GeneralsDetonateButtonLogic : ChromeLogic
	{
		public const string OrderName = "GeneralsDetonate";

		[ObjectCreator.UseCtor]
		public GeneralsDetonateButtonLogic(Widget widget, World world)
		{
			var button = widget.Get<ButtonWidget>("DETONATE_BUTTON");

			// Retail's button is an icon (SUSuicideAttk). When the pack ships that image (chrome collection and image named by DETONATE_ICON in the layout) the button
			// becomes the icon, anchored at its old bottom edge; with no such image the text button stays exactly as it was. TryGetImage returns null for a missing
			// collection or image (GetImage would throw), so a pack without the art loads and plays.
			var icon = button.GetOrNull<ImageWidget>("DETONATE_ICON");
			var sprite = icon != null ? ChromeProvider.TryGetImage(icon.ImageCollection, icon.ImageName) : null;
			if (icon != null && sprite != null)
			{
				var w = (int)sprite.Size.X;
				var h = (int)sprite.Size.Y;
				button.Bounds.Y += button.Bounds.Height - h;
				button.Bounds.Width = w;
				button.Bounds.Height = h;
				button.GetText = () => "";
				icon.Bounds = new WidgetBounds(0, 0, w, h);
				icon.IsVisible = () => true;
			}

			bool Eligible(Actor a) => a.Owner == world.LocalPlayer && a.IsInWorld && !a.IsDead
				&& a.TraitsImplementing<ToggleConditionOnOrder>().Any(t => t.Info.OrderName == OrderName && !t.IsTraitDisabled && !t.IsTraitPaused);

			widget.IsVisible = () => world.LocalPlayer != null && world.Selection.Actors.Any(Eligible);

			button.OnClick = () =>
			{
				// ToList: the orders kill the actors, which leaves the selection while it is read
				foreach (var a in world.Selection.Actors.Where(Eligible).ToList())
					world.IssueOrder(new Order(OrderName, a, false));
			};
		}
	}
}
