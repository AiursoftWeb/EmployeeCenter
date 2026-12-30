using System.Globalization;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class LeaveTests
{
    private readonly HttpClient _http;
    private IHost? _server;

    public LeaveTests()
    {
        var cookieContainer = new CookieContainer();
        var handler = new HttpClientHandler
        {
            CookieContainer = cookieContainer,
            AllowAutoRedirect = false // We need to handle redirects manually to check locations
        };
        _http = new HttpClient(handler);
    }

    [TestInitialize]
    public async Task CreateServer()
    {
        using var reservation = new TestPortReservation();
        _http.BaseAddress = new Uri($"http://localhost:{reservation.Port}");
        _server = await AppAsync<Startup>([], port: reservation.Port);
        try
        {
            reservation.ConfigureServer(_server);
            await _server.UpdateDbAsync<EmployeeCenterDbContext>();
            await _server.SeedAsync();
            await _server.StartAsync();
        }
        catch
        {
            _server.Dispose();
            throw;
        }
    }

    [TestCleanup]
    public async Task CleanServer()
    {
        if (_server == null) return;
        await _server.StopAsync();
        _server.Dispose();
    }

    private async Task<string> GetAntiCsrfToken(string url)
    {
        var response = await _http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(html,
            @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        if (!match.Success)
        {
            throw new InvalidOperationException($"Could not find anti-CSRF token on page: {url}");
        }

        return match.Groups[1].Value;
    }



    private async Task<int> GetLatestLeaveId(string userId)
    {
        using var scope = _server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var leave = await db.LeaveApplications
            .Where(l => l.UserId == userId)
            .OrderByDescending(l => l.Id)
            .FirstOrDefaultAsync();
        return leave?.Id ?? 0;
    }



    // Helper to get user ID based on email
    private async Task<string> GetUserIdByEmail(string email)
    {
        using var scope = _server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var user = await db.Users.FirstAsync(u => u.Email == email);
        return user.Id;
    }

    private async Task Login(string email, string password)
    {
        var loginToken = await GetAntiCsrfToken("/Account/Login");
        var loginContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "EmailOrUserName", email },
            { "Password", password },
            { "__RequestVerificationToken", loginToken }
        });
        var response = await _http.PostAsync("/Account/Login", loginContent);
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
    }

    [TestMethod]
    public async Task CanSearchAnyoneLeaveHistoryWithPermissionTest()
    {
        // 1. Login as admin (who has CanApproveAnyLeave)
        await Login("admin@default.com", "Admin@123456!");

        // 2. Create another user (target user)
        var targetUserEmail = $"target-{Guid.NewGuid()}@aiursoft.com";
        string targetUserId;
        using (var scope = _server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var targetUser = new User
            {
                UserName = targetUserEmail.Split('@')[0],
                Email = targetUserEmail,
                DisplayName = "Target User",
                AvatarRelativePath = User.DefaultAvatarPath
            };
            var result = await userManager.CreateAsync(targetUser, "Test-Password-123");
            Assert.IsTrue(result.Succeeded);
            targetUserId = targetUser.Id;

            // Give some leave records to target user
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.LeaveApplications.Add(new LeaveApplication
            {
                UserId = targetUserId,
                LeaveType = LeaveType.AnnualLeave,
                StartDate = DateTime.UtcNow.Date.AddDays(5),
                EndDate = DateTime.UtcNow.Date.AddDays(7),
                TotalDays = 3,
                Reason = "Target's Vacation",
                IsPending = true,
                IsApproved = false,
                SubmittedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // 3. Admin visits Team Calendar with searchUserId
        var response = await _http.GetAsync($"/Leave/TeamCalendar?searchUserId={targetUserId}");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var html = await response.Content.ReadAsStringAsync();

        // 4. Verify search results are present
        StringAssert.Contains(html, "Leave History: Target User");
        StringAssert.Contains(html, "Target&#x27;s Vacation"); // HTML encoded
        StringAssert.Contains(html, "Pending");
    }

    [TestMethod]
    public async Task LeaveWithdrawalTest()
    {
        var email = $"test-{Guid.NewGuid()}@aiursoft.com";
        var password = "Test-Password-123";

        // 1. Register and Login
        var registerToken = await GetAntiCsrfToken("/Account/Register");
        var registerContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Email", email },
            { "Password", password },
            { "ConfirmPassword", password },
            { "__RequestVerificationToken", registerToken }
        });
        await _http.PostAsync("/Account/Register", registerContent);

        // 2. Initialize Allocation (Visit Index)
        await _http.GetAsync("/Leave/Index");

        // 3. Apply for FUTURE leave within the current calendar year. The server rejects
        // applications beyond Dec 31 and withdrawals within 24 hours of the start date, so
        // prefer a date comfortably in the future but never beyond the current year. Near
        // the year end (Dec 30-31) the only remaining in-year date starts within 24 hours:
        // apply for it anyway and expect the withdrawal to be rejected.
        // Mark the selected date as a work day so the test remains deterministic around public holidays and year boundaries.
        var today = DateTime.UtcNow.Date;
        var yearEnd = new DateTime(today.Year, 12, 31);
        var preferredLeaveDate = today.AddDays(30);
        var futureLeaveDate = preferredLeaveDate <= yearEnd ? preferredLeaveDate : yearEnd;
        var canWithdraw = DateTime.UtcNow.AddHours(24) <= futureLeaveDate;
        var userId = await GetUserIdByEmail(email);
        using (var scope = _server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var existingHoliday = await db.AdjustedHolidays.FirstOrDefaultAsync(h => h.Date == futureLeaveDate);
            if (existingHoliday == null)
            {
                db.AdjustedHolidays.Add(new AdjustedHoliday
                {
                    Date = futureLeaveDate,
                    Type = HolidayType.WorkDay,
                    Reason = "Deterministic work day for leave withdrawal test"
                });
            }
            else
            {
                existingHoliday.Type = HolidayType.WorkDay;
            }
            await db.SaveChangesAsync();
        }

        var applyToken = await GetAntiCsrfToken("/Leave/Apply");
        var applyContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "LeaveType", "AnnualLeave" },
            { "StartDate", futureLeaveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            { "EndDate", futureLeaveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            { "Reason", "Vacation" },
            { "__RequestVerificationToken", applyToken }
        });
        var applyResponse = await _http.PostAsync("/Leave/Apply", applyContent);
        Assert.AreEqual(HttpStatusCode.Found, applyResponse.StatusCode);

        // Get Leave ID
        var leaveId = await GetLatestLeaveId(userId);
        Assert.AreNotEqual(0, leaveId);

        // 4. Withdraw validity Check (Date < StartDate)
        // Today < Tomorrow => OK.

        // 5. Withdraw
        // Note: Withdraw is POST /Leave/Withdraw/{id} ? No, usually POST form data or query string?
        // Controller: public async Task<IActionResult> Withdraw(int id)
        // In ASP.NET Core MVC, if parameter is 'id', it can come from Route or Form or Query.
        // The form action is asp-route-id="@item.Id", so it generates /Leave/Withdraw/123
        // And method is POST.

        // Need token for withdraw form? Yes, ValidateAntiForgeryToken is on.
        // The withdraw form on the Index page only renders for leaves starting more than
        // 24 hours from now, so near the year end we take any token from the Apply page
        // instead (the antiforgery token is not bound to a specific form).
        var withdrawToken = await GetAntiCsrfToken("/Leave/Apply");

        // The form submits to /Leave/Withdraw/{id}
        var withdrawResponse = await _http.PostAsync($"/Leave/Withdraw/{leaveId}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "__RequestVerificationToken", withdrawToken }
        }));

        // The leave starts within 24 hours near the year end, so the server must refuse
        // the withdrawal. Otherwise the withdrawal succeeds and the leave is marked withdrawn.
        if (canWithdraw)
        {
            Assert.AreEqual(HttpStatusCode.Found, withdrawResponse.StatusCode); // Redirect to Index
        }
        else
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, withdrawResponse.StatusCode);
        }

        // 6. Verify IsWithdrawn
        using (var scope = _server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var leave = await db.LeaveApplications.FindAsync(leaveId);
            Assert.AreEqual(canWithdraw, leave!.IsWithdrawn);
        }
    }

    [TestMethod]
    public async Task CannotWithdrawStartedLeaveTest()
    {
        var email = $"test-{Guid.NewGuid()}@aiursoft.com";
        var password = "Test-Password-123";

        // 1. Register
        var registerToken = await GetAntiCsrfToken("/Account/Register");
        var registerContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
             { "Email", email },
             { "Password", password },
             { "ConfirmPassword", password },
             { "__RequestVerificationToken", registerToken }
        });
        await _http.PostAsync("/Account/Register", registerContent);

        // 2. Visit Index to init
        await _http.GetAsync("/Leave/Index");

        // 3. Apply for TODAY leave (Already started)
        var today = DateTime.UtcNow.Date;
        while (today.DayOfWeek == DayOfWeek.Saturday || today.DayOfWeek == DayOfWeek.Sunday)
        {
            today = today.AddDays(-1);
        }

        var applyToken = await GetAntiCsrfToken("/Leave/Apply");
        var yearEnd = new DateTime(today.Year, 12, 31);
        var endDate = today.AddDays(14) <= yearEnd ? today.AddDays(14) : yearEnd;
        var applyContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "LeaveType", "AnnualLeave" },
            { "StartDate", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            { "EndDate", endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            { "Reason", "Sick" },
            { "__RequestVerificationToken", applyToken }
        });
        var applyResponse = await _http.PostAsync("/Leave/Apply", applyContent);
        Assert.AreEqual(HttpStatusCode.Found, applyResponse.StatusCode);

        // Get Leave ID
        var userId = await GetUserIdByEmail(email);
        var leaveId = await GetLatestLeaveId(userId);

        // 4. Attempt Withdraw
        // Since the leave has started, the "Withdraw" button (and its form) is NOT rendered on Index.
        // So we cannot get the token from Index page. We must get it from another page, e.g. Apply.
        var withdrawToken = await GetAntiCsrfToken("/Leave/Apply");
        var withdrawResponse = await _http.PostAsync($"/Leave/Withdraw/{leaveId}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "__RequestVerificationToken", withdrawToken }
        }));

        // 5. Assert Failure
        // Controller returns BadRequest("Cannot withdraw...") -> 400
        Assert.AreEqual(HttpStatusCode.BadRequest, withdrawResponse.StatusCode);

        // 6. Verify DB Not Withdrawn
        using (var scope = _server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var leave = await db.LeaveApplications.FindAsync(leaveId);
            Assert.IsFalse(leave!.IsWithdrawn);
        }
    }

    [TestMethod]
    public async Task TeamCalendarIncludesSelfTest()
    {
        var email = $"test-{Guid.NewGuid()}@aiursoft.com";
        var password = "Test-Password-123";

        // 1. Register and Login
        var registerToken = await GetAntiCsrfToken("/Account/Register");
        var registerContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Email", email },
            { "Password", password },
            { "ConfirmPassword", password },
            { "__RequestVerificationToken", registerToken }
        });
        await _http.PostAsync("/Account/Register", registerContent);

        // 2. Initialize Allocation (Visit Index)
        await _http.GetAsync("/Leave/Index");

        // 3. Create an approved leave directly in DB
        var userId = await GetUserIdByEmail(email);
        var today = DateTime.UtcNow.Date;

        using (var scope = _server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var leave = new LeaveApplication
            {
                UserId = userId,
                LeaveType = LeaveType.AnnualLeave,
                StartDate = today.AddDays(10),
                EndDate = today.AddDays(12),
                TotalDays = 3,
                Reason = "Vacation",
                IsPending = false, // Approved
                IsApproved = true,
                SubmittedAt = DateTime.UtcNow,
                ReviewedAt = DateTime.UtcNow,
                ReviewedById = userId // Self approved for test simplicity
            };
            db.LeaveApplications.Add(leave);
            await db.SaveChangesAsync();
        }

        // 4. Visit Team Calendar
        var response = await _http.GetAsync("/Leave/TeamCalendar");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var html = await response.Content.ReadAsStringAsync();

        // 5. Verify "Me" is present
        StringAssert.Contains(html, "Me", "The Team Calendar page should contain the text 'Me'.");

        // Also verify the user's email is present
        StringAssert.Contains(html, email, "The Team Calendar page should contain the user's email.");
    }

    [TestMethod]
    public async Task IncomingViewRendersTest()
    {
        var email = $"admin-{Guid.NewGuid()}@aiursoft.com";
        var password = "Test-Password-123";

        // 1. Register
        var registerToken = await GetAntiCsrfToken("/Account/Register");
        var registerContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Email", email },
            { "Password", password },
            { "ConfirmPassword", password },
            { "__RequestVerificationToken", registerToken }
        });
        await _http.PostAsync("/Account/Register", registerContent);

        // 2. Visit Incoming (Requires permission, but seeding usually gives admin rights or first user is admin)
        var response = await _http.GetAsync("/Leave/Incoming");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var html = await response.Content.ReadAsStringAsync();

        // 3. Verify table headers (including the ones we fixed)
        StringAssert.Contains(html, "Applicant", "Incoming view should have 'Applicant' column.");
        StringAssert.Contains(html, "Type", "Incoming view should have 'Type' column.");
        StringAssert.Contains(html, "Period", "Incoming view should have 'Period' column.");
        StringAssert.Contains(html, "Days", "Incoming view should have 'Days' column.");
        StringAssert.Contains(html, "Reason", "Incoming view should have 'Reason' column.");
        StringAssert.Contains(html, "Submitted", "Incoming view should have 'Submitted' column.");
        StringAssert.Contains(html, "Actions", "Incoming view should have 'Actions' column.");
    }

    [TestMethod]
    public async Task HolidayAdjustmentAffectsLeaveCalculationTest()
    {
        var email = $"test-{Guid.NewGuid()}@aiursoft.com";
        var password = "Test-Password-123";

        // 1. Register and Login
        var registerToken = await GetAntiCsrfToken("/Account/Register");
        var registerContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Email", email },
            { "Password", password },
            { "ConfirmPassword", password },
            { "__RequestVerificationToken", registerToken }
        });
        await _http.PostAsync("/Account/Register", registerContent);

        // 2. Initialize Allocation (Visit Index)
        await _http.GetAsync("/Leave/Index");

        // 3. Find a Saturday whose surrounding Friday-to-Sunday range is inside the current year.
        // Near the end of December, use the previous Saturday so the request remains valid.
        var today = DateTime.UtcNow.Date;
        var targetSaturday = today;
        while (targetSaturday.DayOfWeek != DayOfWeek.Saturday)
        {
            targetSaturday = targetSaturday.AddDays(1);
        }

        if (targetSaturday.AddDays(1).Year != today.Year)
        {
            targetSaturday = today;
            while (targetSaturday.DayOfWeek != DayOfWeek.Saturday)
            {
                targetSaturday = targetSaturday.AddDays(-1);
            }
        }

        // Test a 3-day leave from Friday to Sunday around the target Saturday.
        var startDate = targetSaturday.AddDays(-1);
        var endDate = targetSaturday.AddDays(1);

        // Normal calculation: Friday + Saturday + Sunday = 1 Working day (Friday only)
        // With Adjustment (Saturday = WorkDay): Friday + Saturday + Sunday = 2 Working days

        // Apply adjustments for the whole range so the result is independent of the external holiday API
        // and any AdjustedHoliday rows seeded by earlier tests (e.g. Friday + 2 days == Sunday).
        using (var scope = _server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var targetDates = new[] { startDate, targetSaturday, endDate };
            var existingAdjustments = await db.AdjustedHolidays
                .Where(h => targetDates.Contains(h.Date))
                .ToListAsync();
            if (existingAdjustments.Count > 0)
            {
                db.AdjustedHolidays.RemoveRange(existingAdjustments);
            }

            db.AdjustedHolidays.AddRange(
                new AdjustedHoliday
                {
                    Date = startDate,
                    Type = HolidayType.WorkDay,
                    Reason = "Regular work day for deterministic leave calculation"
                },
                new AdjustedHoliday
                {
                    Date = targetSaturday,
                    Type = HolidayType.WorkDay,
                    Reason = "Compensatory work day"
                },
                new AdjustedHoliday
                {
                    Date = endDate,
                    Type = HolidayType.RestDay,
                    Reason = "Weekend rest day for deterministic leave calculation"
                });
            await db.SaveChangesAsync();
        }

        // Apply for leave enveloping the Saturday
        var applyToken = await GetAntiCsrfToken("/Leave/Apply");
        var applyContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "LeaveType", "AnnualLeave" },
            { "StartDate", startDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            { "EndDate", endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            { "Reason", "Vacation over adjusted weekend" },
            { "__RequestVerificationToken", applyToken }
        });

        var applyResponse = await _http.PostAsync("/Leave/Apply", applyContent);
        Assert.AreEqual(HttpStatusCode.Found, applyResponse.StatusCode);

        // Verify total days calculated
        var userId = await GetUserIdByEmail(email);
        var leaveId = await GetLatestLeaveId(userId);

        using (var scope = _server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var leave = await db.LeaveApplications.FindAsync(leaveId);
            Assert.IsNotNull(leave);

            // Since Friday is normal working day + Saturday is now adjusted as working day = 2 days
            Assert.AreEqual(2m, leave.TotalDays);
        }
    }
}
