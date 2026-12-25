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
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.Generals.Widgets.Logic
{
	[Desc("Generals Nuke Cannon warhead buttons: stock's two SWITCH_WEAPON buttons. The root widget is shown only while a selected, locally owned actor has an",
		"enabled GeneralsWarheadChoice (the rules gate it on the Neutron Shells upgrade). The button of the warhead every selected cannon has is highlighted.")]
	public class GeneralsWarheadButtonLogic : ChromeLogic
	{
		[ObjectCreator.UseCtor]
		public GeneralsWarheadButtonLogic(Widget widget, World world)
		{
			bool Eligible(Actor a) => a.Owner == world.LocalPlayer && a.IsInWorld && !a.IsDead
				&& a.TraitsImplementing<GeneralsWarheadChoice>().Any(t => !t.IsTraitDisabled);

			bool AllSecond(bool second) => world.Selection.Actors.Where(Eligible)
				.All(a => a.TraitsImplementing<GeneralsWarheadChoice>().First(t => !t.IsTraitDisabled).Second == second);

			widget.IsVisible = () => world.LocalPlayer != null && world.Selection.Actors.Any(Eligible);

			void Wire(string id, string orderName, bool second)
			{
				var button = widget.Get<ButtonWidget>(id);
				button.IsHighlighted = () => AllSecond(second);
				button.OnClick = () =>
				{
					foreach (var a in world.Selection.Actors.Where(Eligible).ToList())
						world.IssueOrder(new Order(orderName, a, false));
				};
			}

			Wire("WARHEAD_FIRST", GeneralsWarheadChoice.FirstOrder, false);
			Wire("WARHEAD_SECOND", GeneralsWarheadChoice.SecondOrder, true);
		}
	}
}
