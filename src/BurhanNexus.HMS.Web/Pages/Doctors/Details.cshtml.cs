using BurhanNexus.HMS.Core.Security;
using BurhanNexus.HMS.Infrastructure.Patients;
using BurhanNexus.HMS.Web.Security;
using Microsoft.AspNetCore.Mvc;

namespace BurhanNexus.HMS.Web.Pages.Doctors;

/// <summary>
/// Update 20: Doctor's Setup → doctor details – all information, profile picture, the doctor's login account (create, reset password,
/// activate / deactivate – Hospital Admin only, checked again in the service), doctor-wise records and links to the doctor's account.
/// </summary>
[HasPermission(Perm.AppointmentsManageDoctors, Perm.DoctorsManageLogins, Perm.DoctorsViewAllConsultations)]
public class DetailsModel : HmsPageModel
{
    private readonly IDoctorSetupService _setup;
    private readonly IConsultationService _consultations;

    public DetailsModel(IDoctorSetupService setup, IConsultationService consultations)
    {
        _setup = setup;
        _consultations = consultations;
    }

    [BindProperty(SupportsGet = true)] public int Id { get; set; }
    public DoctorSetupRow Row { get; private set; } = null!;
    public bool CanLogins { get; private set; }
    public bool CanEdit { get; private set; }
    public bool CanRecords { get; private set; }
    public IReadOnlyList<ConsultationNoteRow> Recent { get; private set; } = Array.Empty<ConsultationNoteRow>();

    private async Task<bool> LoadAsync()
    {
        ViewData["Nav"] = "appointments";
        ViewData["DoctorTab"] = "doctors";
        var row = await _setup.GetAsync(Id);
        if (row is null) return false;
        Row = row;
        CanLogins = await CanAsync(Perm.DoctorsManageLogins) && await CanAsync(Perm.UsersAdd);
        CanEdit = await CanAsync(Perm.AppointmentsManageDoctors);
        CanRecords = await CanAsync(Perm.DoctorsViewAllConsultations);
        if (CanRecords) Recent = await _consultations.ListAsync(new ConsultationQuery { DoctorId = Id, Take = 10 });
        return true;
    }

    public async Task<IActionResult> OnGetAsync() => await LoadAsync() ? Page() : NotFound();

    public async Task<IActionResult> OnGetPhotoAsync()
    {
        var p = await _setup.PhotoAsync(Id);
        return p is null ? NotFound() : File(p.Data, p.ContentType);
    }

    private IActionResult Back(ServiceResultLike r, string ok)
    {
        if (r.Succeeded) FlashSuccess = ok; else FlashError = r.Error;
        return Redirect($"/Doctors/Details/{Id}#login");
    }

    private sealed record ServiceResultLike(bool Succeeded, string Error);

    public async Task<IActionResult> OnPostCreateLoginAsync(string? username, string? password, bool mustChange)
    {
        if (await DenyUnlessAsync(Perm.DoctorsManageLogins) is { } deny) return deny;
        var r = await _setup.CreateLoginAsync(Id, username ?? "", password ?? "", mustChange);
        return Back(new(r.Succeeded, r.ErrorText), $"Login '{username?.Trim()}' created. The doctor can sign in on any hospital computer.");
    }

    public async Task<IActionResult> OnPostResetPasswordAsync(string? password, bool mustChange)
    {
        if (await DenyUnlessAsync(Perm.DoctorsManageLogins) is { } deny) return deny;
        var r = await _setup.ResetPasswordAsync(Id, password ?? "", mustChange);
        return Back(new(r.Succeeded, r.ErrorText), "Password reset. Open sessions of the doctor were signed out.");
    }

    public async Task<IActionResult> OnPostSetLoginAsync(bool active)
    {
        if (await DenyUnlessAsync(Perm.DoctorsManageLogins) is { } deny) return deny;
        var r = await _setup.SetLoginActiveAsync(Id, active);
        return Back(new(r.Succeeded, r.ErrorText), active ? "Login activated." : "Login deactivated – the doctor can no longer sign in.");
    }
}
