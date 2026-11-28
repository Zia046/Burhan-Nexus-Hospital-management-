using BurhanNexus.HMS.Core.Domain;
using BurhanNexus.HMS.Core.Security;
using BurhanNexus.HMS.Infrastructure.Patients;
using BurhanNexus.HMS.Infrastructure.Persistence;
using BurhanNexus.HMS.Infrastructure.Services;
using BurhanNexus.HMS.Web.Security;
using Microsoft.EntityFrameworkCore;

namespace BurhanNexus.HMS.Web.Pages.Doctors;

/// <summary>
/// Update 20: the doctor's own workspace ("My Consultations") – today's patients booked with him (read only; Reception manages the queue),
/// patient search and his recent consultations. Doctors cannot register patients or create bookings.
/// </summary>
[HasPermission(Perm.DoctorsConsult)]
public class IndexModel : HmsPageModel
{
    private readonly IConsultationService _consultations;
    private readonly IPatientService _patients;
    private readonly HmsDbContext _db;
    private readonly HospitalClock _clock;

    public IndexModel(IConsultationService consultations, IPatientService patients, HmsDbContext db, HospitalClock clock)
    {
        _consultations = consultations;
        _patients = patients;
        _db = db;
        _clock = clock;
    }

    [Microsoft.AspNetCore.Mvc.BindProperty(SupportsGet = true)] public string? Q { get; set; }
    public Doctor? Me { get; private set; }
    public DateOnly Today { get; private set; }
    public IReadOnlyList<Appointment> TodayList { get; private set; } = Array.Empty<Appointment>();
    public HashSet<long> Consulted { get; private set; } = new();
    public IReadOnlyList<PatientListItem> Found { get; private set; } = Array.Empty<PatientListItem>();
    public IReadOnlyList<ConsultationNoteRow> Recent { get; private set; } = Array.Empty<ConsultationNoteRow>();

    public async Task OnGetAsync()
    {
        ViewData["Nav"] = "doctor-workspace";
        Today = await _clock.TodayAsync();
        Me = (await _consultations.AccessAsync()).OwnDoctor;
        if (!string.IsNullOrWhiteSpace(Q) && await CanAsync(Perm.PatientsSearch))
            Found = (await _patients.SearchAsync(new PatientSearchQuery { Q = Q.Trim(), PageSize = 20 })).Items;
        if (Me is null) return;
        TodayList = await _db.Appointments.AsNoTracking().Include(a => a.Patient)
            .Where(a => a.DoctorId == Me.Id && a.AppointmentDate == Today && a.Status != AppointmentStatus.Cancelled)
            .OrderBy(a => a.TokenNumber).ToListAsync();
        var ids = TodayList.Select(a => a.Id).ToList();
        Consulted = (await _db.Consultations.AsNoTracking().Where(c => c.AppointmentId != null && ids.Contains(c.AppointmentId.Value)).Select(c => c.AppointmentId!.Value).ToListAsync()).ToHashSet();
        Recent = await _consultations.ListAsync(new ConsultationQuery { DoctorId = Me.Id, Take = 15 });
    }
}
