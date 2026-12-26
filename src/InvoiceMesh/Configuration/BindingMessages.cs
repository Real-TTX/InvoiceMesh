using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;

namespace InvoiceMesh.Configuration;

/// <summary>What a form says when a value does not fit its field at all ("abc" for a number): in German, and without the name of the property.</summary>
public static class BindingMessages
{
    private const string Missing = "Bitte gib einen Wert ein.";
    private const string NoNumber = "Bitte gib eine Zahl ein.";
    private const string Invalid = "Dieser Wert ist hier nicht möglich.";

    public static void UseGerman(DefaultModelBindingMessageProvider messages)
    {
        messages.SetMissingBindRequiredValueAccessor(_ => Missing);
        messages.SetMissingKeyOrValueAccessor(() => Missing);
        messages.SetMissingRequestBodyRequiredValueAccessor(() => Missing);
        messages.SetValueMustNotBeNullAccessor(_ => Missing);
        messages.SetAttemptedValueIsInvalidAccessor((value, _) => $"„{value}“ ist hier nicht möglich.");
        messages.SetNonPropertyAttemptedValueIsInvalidAccessor(value => $"„{value}“ ist hier nicht möglich.");
        messages.SetUnknownValueIsInvalidAccessor(_ => Invalid);
        messages.SetNonPropertyUnknownValueIsInvalidAccessor(() => Invalid);
        messages.SetValueIsInvalidAccessor(_ => Invalid);
        messages.SetValueMustBeANumberAccessor(_ => NoNumber);
        messages.SetNonPropertyValueMustBeANumberAccessor(() => NoNumber);
    }
}
