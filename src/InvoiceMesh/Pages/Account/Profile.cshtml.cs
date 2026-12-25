using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Data;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Account;

/// <summary>Name, telephone and theme of the person who is signed in. The address belongs to the administration.</summary>
public sealed class ProfileModel(UserService users, ICurrentUser current, SignInService signIn) : AccountPage(users, current)
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Bitte gib deinen Namen ein.")]
        [Display(Name = "Name")]
        public string DisplayName { get; set; } = "";

        [Display(Name = "Telefon")]
        public string? Phone { get; set; }

        [Display(Name = "Darstellung")]
        public string Theme { get; set; } = "system";
    }

    protected override string TabKey => "profile";

    [BindProperty]
    public InputModel Profile { get; set; } = new();

    public async Task OnGetAsync()
    {
        await LoadAsync();
        Profile = new InputModel { DisplayName = Me.DisplayName, Phone = Me.Phone, Theme = Me.Theme };
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadAsync();
        if (!ModelState.IsValid)
        {
            return Page();
        }

        await Users.SaveProfileAsync(Me, Profile.DisplayName, Profile.Phone, Profile.Theme, HttpContext.RequestAborted);
        await signIn.RefreshAsync(HttpContext, Me);
        Flash("Dein Profil ist gespeichert.");
        return RedirectToPage();
    }
}
