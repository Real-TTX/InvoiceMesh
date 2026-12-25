using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Core.Validation.Official;

namespace InvoiceMesh.Tests.Core;

/// <summary>The rules an XRechnung is checked with.</summary>
public static class OfficialRuleIds
{
    public static IReadOnlyList<string> Of(InvoiceSyntax syntax, CheckScope scope) => OfficialRules.RuleIds(OfficialProfile.XRechnung, syntax, scope);
}
