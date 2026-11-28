using BurhanNexus.HMS.Core.Security;
using BurhanNexus.HMS.Infrastructure.Patients;
using BurhanNexus.HMS.Web.Security;
using Microsoft.AspNetCore.Mvc;

namespace BurhanNexus.HMS.Web.Pages.Doctors;

/// <summary>
/// Update 20: doctor-wise patient records – doctor, patient, Patient ID, date, diagnosis, prescription, treatment notes, follow-up.
/// A doctor sees only his own; "View All Doctors' Consultations" chooses any doctor.
/// </summary>
[HasPermission(Perm.DoctorsConsult, Perm.DoctorsViewAllConsultations)]
public class RecordsModel : HmsPageModel
{
    private readonly IConsultationService _consultations;
    private readonly IRegistrationSetupService _setup;

    public RecordsModel(IConsultationService consultations, IRegistrationSetupService setup)
    {
        _consultations = consultations;
        _setup = setup;
    }

    [BindProperty(SupportsGet = true)] public int? DoctorId { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    public bool CanViewAll { get; private set; }
    public string? OwnName { get; private set; }
    public IReadOnlyList<BurhanNexus.HMS.Core.Domain.Doctor> Doctors { get; private set; } = Array.Empty<BurhanNexus.HMS.Core.Domain.Doctor>();
    public IReadOnlyList<ConsultationNoteRow> Rows { get; private set; } = Array.Empty<ConsultationNoteRow>();

    public async Task OnGetAsync()
    {
        var access = await _consultations.AccessAsync();
        CanViewAll = access.CanViewAll;
        ViewData["Nav"] = CanViewAll ? "appointments" : "doctor-workspace";
        ViewData["DoctorTab"] = "records";
        if (!CanViewAll)
        {
            // Only the doctor's own records (a login without a doctor sees nothing).
            DoctorId = access.OwnDoctor?.Id ?? -1;
            OwnName = access.OwnDoctor?.Name;
        }
        else Doctors = await _setup.DoctorsAsync(activeOnly: false);
        Rows = await _consultations.ListAsync(new ConsultationQuery { DoctorId = DoctorId, From = From, To = To, Search = Q, Take = 500 });
    }
}
