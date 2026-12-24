#if CAMEO_DEV_LOGGING
namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// ROUTE-REASON-01 part 1: the sub-cause of the last route check, written only on the tech-contest unreachable row.
	// Observation only; DEV build only. Set on the refusal paths of TryRouteCore and SafeRoute.
	public partial class EngineerBotModule
	{
		string routeCauseDev = "";
	}
}
#endif
