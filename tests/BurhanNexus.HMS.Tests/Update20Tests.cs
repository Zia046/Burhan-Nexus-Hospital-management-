using System.Net;
using BurhanNexus.HMS.Core.Abstractions;
using BurhanNexus.HMS.Core.Domain;
using BurhanNexus.HMS.Core.Security;
using Microsoft.EntityFrameworkCore;
using static BurhanNexus.HMS.Tests.F;

namespace BurhanNexus.HMS.Tests;

/// <summary>
/// Update 20 – Doctor's Setup: PMDC / designation / e-mail / picture, doctor login accounts created by the Admin, the restricted Doctor
/// role, consultations with revision history, prescription printing, doctor-wise records, inactive doctors and LAN-only doctor access.
/// (Part of AppointmentTests to reuse its doctor / booking helpers.)
/// </summary>
public partial class AppointmentTests
{
    private const string DocPassword = "Doc#Pass2026";

    private async Task<int> SetupDoctorAsync(Browser admin, string name, string pmdc, string designation = "Consultant Physician")
    {
        var r = await admin.PostFormAsync("/Appointments/Doctors?new=true", new[]
        {
            P("Form.Name", name), P("Form.Qualification", "MBBS, FCPS"), P("Form.Specialty", "Medicine"), P("Form.RegistrationNumber", pmdc),
            P("Form.Designation", designation), P("Form.Email", "doctor@example.test"), P("Form.ContactNumber", "0300-1234567"),
            P("Form.IsActive", "true"), P("FeeIsFree", "true")
        }, "/Appointments/Doctors");
        Assert.True(r.StatusCode == HttpStatusCode.Redirect, "Add doctor: " + Errors(await r.Content.ReadAsStringAsync()));
        await using var db = Factory.NewDb();
        return await db.Doctors.Where(d => d.Name == name).Select(d => d.Id).SingleAsync();
    }

    private async Task<Browser> DoctorLoginAsync(Browser admin, int doctorId, string username)
    {
        var r = await admin.PostFormAsync($"/Doctors/Details/{doctorId}", new[] { P("username", username), P("password", DocPassword) },
            $"/Doctors/Details/{doctorId}?handler=CreateLogin");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        await using (var db = Factory.NewDb())
            Assert.True(await db.Doctors.AnyAsync(d => d.Id == doctorId && d.UserId != null), "Login was not linked: " + await (await admin.GetAsync($"/Doctors/Details/{doctorId}")).Content.ReadAsStringAsync());
        var b = Factory.NewBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await LoginAsync(b, username, DocPassword)).StatusCode);
        return b;
    }

    private async Task<long> ConsultAsync(Browser doc, long patientId, string diagnosis, string prescription, long? appointmentId = null, DateOnly? followUp = null)
    {
        var url = $"/Doctors/Consult?patientId={patientId}" + (appointmentId is long a ? $"&appointmentId={a}" : "");
        var fields = new List<KeyValuePair<string, string>> { P("Form.Diagnosis", diagnosis), P("Form.Prescription", prescription), P("Form.TreatmentNotes", "Rest and fluids") };
        if (followUp is DateOnly f) fields.Add(P("Form.FollowUpDate", f.ToString("yyyy-MM-dd")));
        var r = await doc.PostFormAsync(url, fields, url);
        Assert.True(r.StatusCode == HttpStatusCode.Redirect, "Consult: " + Errors(await r.Content.ReadAsStringAsync()));
        return long.Parse(r.Headers.Location!.OriginalString.Split('/').Last());
    }

    [Fact]
    public async Task Update20_doctors_setup_keeps_doctor_functions_and_adds_pmdc_designation_email_photo_and_details()
    {
        await SetupAsync("Private");
        var admin = await LoginAdminAsync();
        var id = await SetupDoctorAsync(admin, "Dr. Setup Twenty", "PMDC-12345-P");

        var list = await admin.GetHtmlAsync("/Appointments/Doctors");
        Assert.Contains("data-doctor-setup", list);
        Assert.Contains("Doctor&#x27;s Setup", list);
        Assert.Contains("PMDC-12345-P", list);
        Assert.Contains("Consultant Physician", list);
        Assert.Contains("No login", list);
        Assert.Contains($"data-doctor=\"{id}\"", list);
        // The renamed section in the menu, and the Doctor-wise Lists are part of it.
        var home = await admin.GetHtmlAsync("/Appointments");
        Assert.Contains("data-doctor-setup", home);
        Assert.Contains("Doctor&#x27;s Setup", await admin.GetHtmlAsync("/"));

        // Edit keeps the existing fields (fee untouched) and stores the picture (type sniffed from the bytes).
        var edit = await admin.PostMultipartAsync($"/Appointments/Doctors?edit={id}", new[]
        {
            P("Form.Name", "Dr. Setup Twenty"), P("Form.Qualification", "MBBS, FCPS"), P("Form.RegistrationNumber", "PMDC-12345-P"),
            P("Form.Designation", "Associate Professor"), P("Form.Email", "setup20@example.test"), P("Form.IsActive", "true")
        }, ("Photo", "me.png", TinyPng, "image/png"), $"/Appointments/Doctors?edit={id}");
        Assert.True(edit.StatusCode == HttpStatusCode.Redirect, "Edit: " + Errors(await edit.Content.ReadAsStringAsync()));
        await using (var db = Factory.NewDb())
        {
            var d = await db.Doctors.SingleAsync(x => x.Id == id);
            Assert.Equal(("Associate Professor", "setup20@example.test", "PMDC-12345-P"), (d.Designation, d.Email, d.RegistrationNumber));
            Assert.True(await db.DoctorPhotos.AnyAsync(p => p.DoctorId == id && p.ContentType == "image/png"));
            Assert.True(await db.ServiceItems.AnyAsync(s => s.DoctorId == id && s.Kind == ServiceKind.Consultation && s.IsActive), "consultation fee service kept");
        }
        var details = await admin.GetHtmlAsync($"/Doctors/Details/{id}");
        Assert.Contains("data-field=\"pmdc\">PMDC-12345-P", details);
        Assert.Contains("data-create-login", details);
        var photo = await admin.GetAsync($"/Doctors/Details/{id}?handler=Photo");
        Assert.Equal(HttpStatusCode.OK, photo.StatusCode);
        Assert.Equal(TinyPng, await photo.Content.ReadAsByteArrayAsync());
        // A wrong file (not an image) is refused.
        var bad = await admin.PostMultipartAsync($"/Appointments/Doctors?edit={id}", new[] { P("Form.Name", "Dr. Setup Twenty"), P("Form.IsActive", "true") },
            ("Photo", "x.png", "not an image"u8.ToArray(), "image/png"), $"/Appointments/Doctors?edit={id}");
        Assert.Equal(HttpStatusCode.Redirect, bad.StatusCode);
        await using (var db = Factory.NewDb()) Assert.Equal(TinyPng, (await db.DoctorPhotos.SingleAsync(p => p.DoctorId == id)).Data);
    }

    [Fact]
    public async Task Update20_doctor_login_has_restricted_permissions_records_consultations_with_revisions_and_prints()
    {
        await SetupAsync("Private");
        var admin = await LoginAdminAsync();
        var id = await SetupDoctorAsync(admin, "Dr. Rx Twenty", "PMDC-777-P");
        var pid = await RegisterPatientAsync(admin, PatientFields("Consult Patient", "Consult Father"));
        var appt = await BookAsync(admin, pid, id, complaint: "Fever");
        var doc = await DoctorLoginAsync(admin, id, "dr.rx20");

        // Unique login: a second login for the same doctor, or a taken username, is refused.
        await admin.PostFormAsync($"/Doctors/Details/{id}", new[] { P("username", "dr.rx20b"), P("password", DocPassword) }, $"/Doctors/Details/{id}?handler=CreateLogin");
        await using (var db = Factory.NewDb())
        {
            Assert.False(await db.Users.AnyAsync(u => u.Username == "dr.rx20b"));
            var userId = (await db.Doctors.SingleAsync(d => d.Id == id)).UserId!.Value;
            Assert.True(await db.UserRoles.AnyAsync(r => r.UserId == userId && r.Role!.Name == "Doctor"));
        }

        // Allowed: own workspace, patient record, lab / radiology history pages.
        var ws = await doc.GetHtmlAsync("/Doctors");
        Assert.Contains($"data-appointment=\"{appt}\"", ws);
        Assert.Equal(HttpStatusCode.OK, (await doc.GetAsync($"/Patients/Profile/{pid}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await doc.GetAsync($"/Lab/Patient/{pid}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await doc.GetAsync($"/Radiology/Patient/{pid}")).StatusCode);
        // Not allowed: registration, OPD / emergency / lab bookings, appointments, payments, finance, pharmacy stock, doctors, staff, settings.
        foreach (var page in new[] { "/Patients/Register", "/Opd/Register", "/Emergency/Register", "/Lab/Book", "/Appointments/Book", "/Appointments",
                     "/Finance/Collect", "/Finance/Dashboard", "/Finance/Revenue", "/Pharmacy/Receive", "/Appointments/Doctors", $"/Doctors/Details/{id}",
                     "/Users", "/Settings", "/Fees" })
            Denied18(await doc.GetAsync(page), page);
        // A doctor cannot create logins (backend check, not only the UI).
        Denied18(await doc.PostFormAsync("/Doctors", new[] { P("username", "x"), P("password", DocPassword) }, $"/Doctors/Details/{id}?handler=CreateLogin"), "create login");

        // Consultation for today's appointment (marks it seen) with a follow-up recommendation (no appointment is booked).
        var today = await TodayAsync();
        var before = await TokensAsync(id, today.AddDays(7));
        var cid = await ConsultAsync(doc, pid, "Acute febrile illness", "Tab. Paracetamol 500 mg 1+1+1 x 5 days\nSyp. ORS", appt, today.AddDays(7));
        Assert.Equal(before, await TokensAsync(id, today.AddDays(7)));
        Assert.Equal(AppointmentStatus.Seen, (await ApptAsync(appt)).Status);

        // Correction needs a reason and keeps the original.
        var url = $"/Doctors/Consult?id={cid}";
        var noReason = await doc.PostFormAsync(url, new[] { P("Form.Diagnosis", "Viral fever"), P("Form.Prescription", "Tab. Paracetamol 500 mg 1+0+1") }, url);
        Assert.Contains("reason", Errors(await noReason.Content.ReadAsStringAsync()));
        var fixedR = await doc.PostFormAsync(url, new[] { P("Form.Diagnosis", "Viral fever"), P("Form.Prescription", "Tab. Paracetamol 500 mg 1+0+1"), P("Reason", "Dose corrected") }, url);
        Assert.Equal(HttpStatusCode.Redirect, fixedR.StatusCode);
        await using (var db = Factory.NewDb())
        {
            var c = await db.Consultations.SingleAsync(x => x.Id == cid);
            Assert.Equal((2, "Viral fever", id), (c.Revision, c.Diagnosis, c.DoctorId));
            var revs = await db.ConsultationRevisions.Where(r => r.ConsultationId == cid).OrderBy(r => r.Revision).ToListAsync();
            Assert.Equal(new[] { "Acute febrile illness", "Viral fever" }, revs.Select(r => r.Diagnosis));
            Assert.Equal("Dose corrected", revs[1].Reason);
        }
        var view = await doc.GetHtmlAsync($"/Doctors/Consultation/{cid}");
        Assert.Contains("data-revision=\"1\"", view);
        Assert.Contains("data-revision=\"2\"", view);

        // Prescription print: doctor's name, qualification, designation, PMDC number.
        var print = WebUtility.HtmlDecode(await doc.GetHtmlAsync($"/Print/Prescription/{cid}"));
        Assert.Contains("data-field=\"doctor\">Dr. Rx Twenty", print);
        Assert.Contains("MBBS, FCPS", print);
        Assert.Contains("Consultant Physician", print);
        Assert.Contains("PMDC No. <b>PMDC-777-P</b>", print);
        Assert.Contains("Tab. Paracetamol 500 mg 1+0+1", print);

        // Doctor-wise records: own only.
        var records = await doc.GetHtmlAsync("/Doctors/Records");
        Assert.Contains($"data-consultation=\"{cid}\"", records);
        Assert.Contains("Consult Patient", records);
        Assert.Contains($"data-consultation=\"{cid}\"", await admin.GetHtmlAsync($"/Doctors/Records?doctorId={id}"));

        // Another doctor can read the patient's history but cannot correct or print the first doctor's prescription.
        var other = await SetupDoctorAsync(admin, "Dr. Other Twenty", "PMDC-888-P");
        var doc2 = await DoctorLoginAsync(admin, other, "dr.other20");
        Assert.DoesNotContain($"data-consultation=\"{cid}\"", await doc2.GetHtmlAsync("/Doctors/Records"));
        Denied18(await doc2.GetAsync($"/Doctors/Consult?id={cid}"), "edit other doctor's consultation");
        Denied18(await doc2.GetAsync($"/Print/Prescription/{cid}"), "print other doctor's prescription");
        var bad = await doc2.PostFormAsync($"/Doctors/Consult?patientId={pid}&appointmentId={appt}", new[] { P("Form.Diagnosis", "x") }, $"/Doctors/Consult?patientId={pid}&appointmentId={appt}");
        Assert.Contains("another doctor", Errors(await bad.Content.ReadAsStringAsync()));

        // Audit trail: login, record access, prescription created / corrected / printed.
        Assert.NotEmpty(await AuditAsync(AuditActions.DoctorLoginCreated));
        Assert.NotEmpty(await AuditAsync(AuditActions.PatientRecordViewed));
        Assert.NotEmpty(await AuditAsync(AuditActions.ConsultationCreated));
        Assert.NotEmpty(await AuditAsync(AuditActions.ConsultationRevised));
        Assert.NotEmpty(await AuditAsync(AuditActions.ConsultationPrinted));
        Assert.Contains(await AuditAsync(AuditActions.LoginSucceeded), a => a.Username == "dr.rx20");
    }

    [Fact]
    public async Task Update20_inactive_doctor_loses_access_immediately_and_admin_manages_the_login()
    {
        await SetupAsync("Private");
        var admin = await LoginAdminAsync();
        var id = await SetupDoctorAsync(admin, "Dr. Inactive Twenty", "PMDC-999-P");
        var doc = await DoctorLoginAsync(admin, id, "dr.inactive20");
        Assert.Equal(HttpStatusCode.OK, (await doc.GetAsync("/Doctors")).StatusCode);

        // Deactivating the doctor deactivates his login and ends the open session.
        var r = await admin.PostFormAsync($"/Appointments/Doctors?edit={id}", new[] { P("Form.Name", "Dr. Inactive Twenty"), P("Form.IsActive", "false") }, $"/Appointments/Doctors?edit={id}");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var after = await doc.GetAsync("/Doctors");
        Assert.True(after.StatusCode == HttpStatusCode.Redirect && after.Headers.Location!.ToString().Contains("/Account/Login"), $"session should end: {(int)after.StatusCode} {after.Headers.Location}");
        Assert.NotEqual(HttpStatusCode.Redirect, (await LoginAsync(Factory.NewBrowser(), "dr.inactive20", DocPassword)).StatusCode);
        // The login cannot be re-activated while the doctor is inactive.
        await admin.PostFormAsync($"/Doctors/Details/{id}", new[] { P("active", "true") }, $"/Doctors/Details/{id}?handler=SetLogin");
        await using (var db = Factory.NewDb())
        {
            var uid = (await db.Doctors.SingleAsync(d => d.Id == id)).UserId!.Value;
            Assert.False((await db.Users.SingleAsync(u => u.Id == uid)).IsActive);
        }

        // Reactivate the doctor, then the Admin activates the login and resets the password.
        await admin.PostFormAsync($"/Appointments/Doctors?edit={id}", new[] { P("Form.Name", "Dr. Inactive Twenty"), P("Form.IsActive", "true") }, $"/Appointments/Doctors?edit={id}");
        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostFormAsync($"/Doctors/Details/{id}", new[] { P("active", "true") }, $"/Doctors/Details/{id}?handler=SetLogin")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostFormAsync($"/Doctors/Details/{id}", new[] { P("password", "New#Doc2026"), P("mustChange", "true") }, $"/Doctors/Details/{id}?handler=ResetPassword")).StatusCode);
        var again = Factory.NewBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await LoginAsync(again, "dr.inactive20", "New#Doc2026")).StatusCode);
        var details = await admin.GetHtmlAsync($"/Doctors/Details/{id}");
        Assert.Contains("data-login-status=\"active\"", details);
        Assert.Contains("must be changed at next sign-in", details);
        // Passwords are never stored or shown in plain text.
        Assert.DoesNotContain("New#Doc2026", details);
        await using (var db = Factory.NewDb())
            Assert.False(await db.UserCredentials.AnyAsync(c => c.PasswordHash.Contains("New#Doc2026") || c.PasswordHash.Contains(DocPassword)));
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("192.168.1.20", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.20.3.4", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("203.0.113.7", false)]
    [InlineData("2001:4860:4860::8888", false)]
    public void Update20_doctor_accounts_are_lan_only(string address, bool local) =>
        Assert.Equal(local, LocalNetwork.IsLocal(address));
}
