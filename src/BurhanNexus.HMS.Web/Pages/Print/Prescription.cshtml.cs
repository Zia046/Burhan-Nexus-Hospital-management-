using BurhanNexus.HMS.Core.Abstractions;
using BurhanNexus.HMS.Core.Domain;
using BurhanNexus.HMS.Core.Security;
using BurhanNexus.HMS.Infrastructure.Patients;
using BurhanNexus.HMS.Infrastructure.Services;
using BurhanNexus.HMS.Web.Security;
using Microsoft.AspNetCore.Mvc;

namespace BurhanNexus.HMS.Web.Pages.Print;

/// <summary>
/// Update 20: the printed prescription of a consultation – doctor's name, qualification, designation and PMDC number, diagnosis,
/// prescription, advice and recommended follow-up. A doctor prints only his own prescriptions. Printing only reads the record.
/// </summary>
[HasPermission(Perm.DoctorsPrintPrescriptions)]
public class PrescriptionModel : HmsPageModel
{
    private readonly IConsultationService _consultations;
    private readonly ISettingsService _settings;
    public PrescriptionModel(IConsultationService consultations, ISettingsService settings) { _consultations = consultations; _settings = settings; }

    [BindProperty(SupportsGet = true)] public string Paper { get; set; } = "A5";
    public Consultation C { get; private set; } = null!;
    public HospitalProfile Hospital { get; private set; } = null!;
    public string AgeText { get; private set; } = "—";

    public async Task<IActionResult> OnGetAsync(long id)
    {
        var c = await _consultations.GetAsync(id);
        if (c is null) return NotFound();
        if (!(await _consultations.AccessAsync()).CanPrintThis(c)) return Forbid();
        C = c;
        Paper = Paper?.ToUpperInvariant() == "A4" ? "A4" : "A5";
        Hospital = (await _settings.GetProfileAsync())!;
        AgeText = AgeCalculator.Of(c.Patient!, c.ConsultationDate)?.ToString() ?? "—";
        await _consultations.LogAccessAsync(AuditActions.ConsultationPrinted, "Consultation", c.Id.ToString(), $"Prescription {c.Number} printed (revision {c.Revision})");
        return Page();
    }
}
