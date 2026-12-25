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

using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.Generals.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("Loads the Generals detonate button (a widget of its own, not part of the shared ingame chrome) over the ingame HUD for a player. It loads on the first tick,",
		"after LoadWidgetAtGameStart has built the HUD (that trait clears the UI when the world loads). Spectators and non-regular worlds get no button.")]
	public class GeneralsDetonateUiInfo : TraitInfo
	{
		[Desc("Widget root (ChromeLayout) to load.")]
		public readonly string Widget = "GENERALS_DETONATE_ROOT";

		public override object Create(ActorInitializer init) { return new GeneralsDetonateUi(this); }
	}

	public class GeneralsDetonateUi : ITick
	{
		readonly GeneralsDetonateUiInfo info;
		bool loaded;

		public GeneralsDetonateUi(GeneralsDetonateUiInfo info)
		{
			this.info = info;
		}

		void ITick.Tick(Actor self)
		{
			if (loaded)
				return;

			loaded = true;
			var world = self.World;
			if (world.Type != WorldType.Regular || world.LocalPlayer == null)
				return;

			Game.LoadWidget(world, info.Widget, Ui.Root, []);
		}
	}
}
