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

using OpenRA.Graphics;
using OpenRA.Mods.Cameo.FileSystem;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.Cameo.Widgets.Logic
{
	// Wires up the Cameo-specific main-menu buttons that the shared MainMenuLogic does not know
	// about, and applies the selected cyberintel UI theme to the menu chrome/text. Attached as a
	// second Logic on the main-menu container so the engine's MainMenuLogic stays untouched.
	public class CameoMainMenuLogic : ChromeLogic
	{
		// The menu title labels that carry a themed colour (their bodies/buttons are handled by walk).
		static readonly string[] TitleIds =
			["MAINMENU_LABEL_TITLE", "SINGLEPLAYER_MENU_TITLE", "EXTRAS_MENU_TITLE", "MAP_EDITOR_MENU_TITLE", "LOCAL_LAUNCH_MENU_TITLE"];

		[ObjectCreator.UseCtor]
		public CameoMainMenuLogic(Widget widget, World world)
		{
#if CAMEO_DEV_LOGGING
			if (CameoDevArgs.IsEnabled("Cameo.VerifyPlaytest") && Game.ModData.Manifest.Id == "cameo-dev")
				Game.RunAfterDelay(500, () => VerifyPlaytest(widget));
#endif
			// Creating a settings module temporarily changes FieldLoader's error handlers.
			// Load the optional settings used by the menu before background rule parsing starts.
			if (Game.LoadingCatalog)
			{
				Game.ModData.GetSettings<AutoSaveSettings>();
				Game.ModData.GetSettings<CameoSettings>();
				Game.ModData.GetSettings<CameoDebugSettings>();
				Game.Settings.GetOrCreate<RemasterSettings>(null);
			}

			var statisticsButton = widget.GetOrNull<ButtonWidget>("STATISTICS_BUTTON");
			if (statisticsButton != null)
				statisticsButton.OnClick = () => Game.WhenMenuReady(() => Ui.OpenWindow("STATISTICS_PANEL", new WidgetArgs
				{
					{ "world", world ?? Game.MenuWorld }
				}), MenuRequest.Panel);

			var progress = widget.GetOrNull<LabelWidget>("STARTUP_PROGRESS");
			if (progress != null)
			{
				progress.IsVisible = () => Game.MenuLoading && Ui.CurrentWindow() == null;
				var maps = FluentProvider.GetMessage("startup-loading-maps");
				var music = FluentProvider.GetMessage("startup-loading-music");
				var scenery = FluentProvider.GetMessage("startup-loading-scenery");
				progress.GetText = () => Game.MenuStage switch
				{
					MenuLoadStage.Music => music,
					MenuLoadStage.Scenery => scenery,
					_ => maps
				};
			}

			var cancel = widget.GetOrNull<ButtonWidget>("CANCEL_STARTUP_ACTION");
			if (cancel != null)
			{
				cancel.IsVisible = () => Game.MenuActionPending && Ui.CurrentWindow() == null;
				cancel.OnClick = Game.CancelMenuAction;
			}

			// Resolve the active theme. When the setting is "random" the concrete pick lives in the
			// static CurrentTheme (set by the loadscreen at boot); a fixed theme names itself.
			var theme = Game.ModData.GetSettings<CameoSettings>().UITheme;
			if (theme == CyberintelThemes.Random)
				theme = CyberintelThemes.CurrentTheme;

			// The native-chrome themes (classic + the imported d2k / CA skins) revert the menu to the
			// stock OpenRA look, drawn from their own dialog.png; every other theme recolours the
			// cyberintel menu text to match its neon family (the panels/buttons are already coloured
			// by the swapped sheet).
			if (theme != null && CyberintelThemes.UsesNativeChrome(theme))
				RevertToClassicChrome(widget);
			else if (theme != null && CyberintelThemes.TryGetMenuColours(theme, out var title, out var text))
			{
				foreach (var id in TitleIds)
				{
					var label = widget.GetOrNull<LabelWidget>(id);
					if (label != null)
						label.TextColor = title;
				}

				SetButtonTextColour(widget, text);
			}
		}

#if CAMEO_DEV_LOGGING
		static void VerifyPlaytest(Widget widget)
		{
			var menu = widget.Get("MAIN_MENU");
			if (!menu.IsVisible())
			{
				Game.RunAfterDelay(250, () => VerifyPlaytest(widget));
				return;
			}

			// SettingsLogic initializes every registered panel when Settings opens.
			menu.Get<ButtonWidget>("SETTINGS_BUTTON").OnClick();
			Game.RunAfterTick(() =>
			{
				var box = Ui.Root.Get<CheckboxWidget>("BOTDECISIONLOG_CHECKBOX");
				if (box.IsChecked() && Game.ModData.GetSettings<CameoDebugSettings>().BotDecisionLog)
					System.IO.File.WriteAllText(System.IO.Path.Combine(Platform.SupportDir, "playtest-menu.ok"), "MAIN_MENU BOTDECISIONLOG_CHECKBOX=ON");
				Game.Exit();
			});
		}
#endif

		static void SetButtonTextColour(Widget widget, Color text)
		{
			foreach (var child in widget.Children)
			{
				if (child is ButtonWidget b && b.Background == "cyberintel-button")
					b.TextColor = text;

				SetButtonTextColour(child, text);
			}
		}

		static void RevertToClassicChrome(Widget widget)
		{
			foreach (var child in widget.Children)
			{
				switch (child)
				{
					case ButtonWidget b when b.Background == "cyberintel-button":
						b.Background = "button";
						b.TextColor = ChromeMetrics.Get<Color>("ButtonTextColor");
						break;
					case BackgroundWidget bg when bg.Background == "cyberintel-panel":
						bg.Background = "dialog";
						break;
					case LabelWidget l:
						l.TextColor = ChromeMetrics.Get<Color>("TextColor");
						break;
				}

				RevertToClassicChrome(child);
			}
		}
	}
}
