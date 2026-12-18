#pragma once

#include "common.h"

namespace steam_mh {

// Initializes IAT hooks for CreateProcessW / CreateProcessA on Steam modules
// and registers LdrRegisterDllNotification for future Steam DLL loads.
void InstallProcessHooks();

// Scans currently loaded modules in the process and applies IAT hooks.
void HookLoadedSteamModules();

// Unregisters DLL notification on shutdown.
void UninstallProcessHooks();

} // namespace steam_mh
