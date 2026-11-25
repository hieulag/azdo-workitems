namespace Azdo.WorkItems;

public static class AzdoClientFactory
{
    public const string OrgVariable = "AZDO_ORG_URL";

    // Org comes from the work item URL first, then the explicit value, then AZDO_ORG_URL.
    public static AzdoClient Create(string? orgUrlFromReference, string? explicitOrgUrl = null)
    {
        var org = orgUrlFromReference
            ?? explicitOrgUrl
            ?? Environment.GetEnvironmentVariable(OrgVariable)
            ?? throw new InvalidOperationException(
                $"Organization unknown. Pass a full work item URL, or set {OrgVariable} "
                + "(e.g. https://dev.azure.com/myorg or https://myorg.visualstudio.com).");

        if (!Uri.TryCreate(org, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException($"'{org}' is not a valid organization URL.");
        }

        return new AzdoClient(new HttpClient(), new AzdoAuthProvider(), WorkItemReference.ExtractOrgUrl(uri));
    }
}
