// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

namespace JPSoftworks.Regedit.Models.Tools;

internal sealed record WorkspaceRestoreOptions(bool ReplaceTabs = false, bool StartInvestigations = false, bool OpenInNewWindow = false);
