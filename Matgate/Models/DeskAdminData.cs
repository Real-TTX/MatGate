using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;

namespace Matgate.Models;

// What Administration -> Remote maintenance shows: the settings, the sessions that run right now (with their mode: watching or controlling), the devices that can be reached without asking
// (step 11: with where they came from and who set them up) and the last sessions (newest first).
// Step 16 E: Branding - the designs of QuickDesk and the permanent links (null: not shown).
public sealed record DeskAdminData(DeskSettings Settings, IReadOnlyList<DeskLogEntry> Recent, IReadOnlyList<DeskActiveSession> Active, IReadOnlyList<DeviceEntry> Devices, DeskBrandingAdminData? Branding = null);

// Step 16 E: what the page "QuickDesk erstellen" offers besides the note - the designs (the default first) and the waiting queues (the server's, the person's groups).
public sealed record DeskQuickChoices(IReadOnlyList<DeskDesign> Designs, IReadOnlyList<(string Queue, string Name)> Queues);
