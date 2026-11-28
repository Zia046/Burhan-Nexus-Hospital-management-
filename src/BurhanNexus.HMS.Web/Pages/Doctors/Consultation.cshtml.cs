using BurhanNexus.HMS.Core.Abstractions;
using BurhanNexus.HMS.Core.Domain;
using BurhanNexus.HMS.Core.Security;
using BurhanNexus.HMS.Infrastructure.Patients;
using BurhanNexus.HMS.Web.Security;
using Microsoft.AspNetCore.Mvc;

namespace BurhanNexus.HMS.Web.Pages.Doctors;

/// <summary>Update 20: one consultation with its full revision history, correction and print buttons.</summary>
[HasPermission(Perm.DoctorsConsult, Perm.DoctorsViewAllConsultations)]
public class ConsultationModel : HmsPageModel
{
    private readonly IConsultationService _consultations;

    public ConsultationModel(IConsultationService consultations) => _consultations = consultations;

    [BindProperty(SupportsGet = true)] public long Id { get; set; }
    public Consultation C { get; private set; } = null!;
    public IReadOnlyList<ConsultationRevision> Revisions { get; private set; } = Array.Empty<ConsultationRevision>();
    public bool CanEdit { get; private set; }
    public bool CanPrint { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        ViewData["Nav"] = "doctor-workspace";
        var c = await _consultations.GetAsync(Id);
        if (c is null) return NotFound();
        var access = await _consultations.AccessAsync();
        if (!access.CanView(c)) return Forbid();
        C = c;
        CanEdit = access.CanEdit(c);
        CanPrint = access.CanPrintThis(c);
        Revisions = await _consultations.RevisionsAsync(Id);
        await _consultations.LogAccessAsync(AuditActions.PatientRecordViewed, "Consultation", c.Id.ToString(), $"Consultation {c.Number} of patient {c.Patient!.PatientNumber} opened");
        return Page();
    }
}
