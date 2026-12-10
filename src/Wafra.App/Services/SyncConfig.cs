using Wafra.UI.Services.Sync;

namespace Wafra.App.Services;

/// <summary>
/// Firebase project for live household sync (see docs/SYNC.md). The Web API key is a public project identifier, not a
/// secret: access is enforced by firebase/firestore.rules and the data is end-to-end encrypted. Empty = sync hidden.
/// </summary>
public static class SyncConfig
{
    public const string FirebaseProjectId = "wafra-sync";
    public const string FirebaseApiKey = "AIzaSyDdqoZAHpXBptie5aBLCUC4jx1kcTNdIk4";
    public const string InviteBaseUrl = "https://d1gmc8j7hozdgi.cloudfront.net";

    public static HouseholdSyncOptions Options => new()
    {
        FirebaseProjectId = FirebaseProjectId, FirebaseApiKey = FirebaseApiKey, InviteBaseUrl = InviteBaseUrl,
    };
}
