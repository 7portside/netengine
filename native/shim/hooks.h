#pragma once

#include <windows.h>

// Installs the Winsock hooks. Safe to call more than once; hooks are installed only once.
// Returns 0 on success or a non-zero error code (used by ShimInit).
int NetEngineInstallHooks();

// Called by ShimInit after a new shared-memory view was stored.
void NetEngineOnSharedMemoryChanged();
