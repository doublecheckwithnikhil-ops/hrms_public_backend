using DocumentFormat.OpenXml.InkML;
using HRMSAPI.Data;
using HRMSAPI.Interfaces;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace HRMSAPI.Utility
{
    public class Backgroundservices : IHostedService, IDisposable
    {
        private const int BATCH_SIZE = 100;
        private const int MAX_RETRY_ATTEMPTS = 3;
        private const int RETRY_DELAY_MS = 1000;
        
        private Timer? _timer;
        private readonly IServiceScopeFactory _serviceScopeFactory;
        private readonly ILogger<Backgroundservices> _logger;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly SemaphoreSlim _executionLock = new(1, 1);
        private bool _isDisposed;

        public Backgroundservices(
            IServiceScopeFactory serviceScopeFactory, 
            ILogger<Backgroundservices> logger, 
            IHttpClientFactory httpClientFactory)
        {
            _serviceScopeFactory = serviceScopeFactory ?? throw new ArgumentNullException(nameof(serviceScopeFactory));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _timer = new Timer(
                async state => await ExecuteTasksWithLock(state),
                null,
                TimeSpan.Zero,
                TimeSpan.FromMinutes(5)
            );

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Backgroundservices is stopping.");
            _timer?.Change(Timeout.Infinite, 0);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_isDisposed) return;

            if (disposing)
            {
                _timer?.Dispose();
                _executionLock.Dispose();
            }

            _isDisposed = true;
        }

        private async Task ExecuteTasksWithLock(object? state)
        {
            if (!await _executionLock.WaitAsync(0))
            {
                _logger.LogWarning("Previous execution is still running, skipping this iteration.");
                return;
            }

            try
            {
                await ExecuteTasks(state);
            }
            finally
            {
                _executionLock.Release();
            }
        }

        private async Task ExecuteTasks(object? state)
        {
            try
            {
                var now = DateTime.UtcNow;
                _logger.LogInformation("ExecuteTasks triggered at {Time}", now);

                if (IsFirstDayOfMonth(now))
                {
                    await ExecuteWithRetry(CreditLeaves, "leave crediting");
                }

                if (IsAttendanceRefreshTime(now))
                {
                    await ExecuteWithRetry(RefreshAttendance, "attendance refresh");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in ExecuteTasks");
            }
        }

        private bool IsFirstDayOfMonth(DateTime time) => 
            time.Day == 1 && time.Hour == 0 && time.Minute == 0;

        private bool IsAttendanceRefreshTime(DateTime time) =>
     time.Minute % 5 == 0;

        private async Task ExecuteWithRetry(Func<Task> operation, string operationName)
        {
            for (int attempt = 1; attempt <= MAX_RETRY_ATTEMPTS; attempt++)
            {
                try
                {
                    await operation();
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error during {Operation} (attempt {Attempt}/{MaxAttempts})", 
                        operationName, attempt, MAX_RETRY_ATTEMPTS);
                    
                    if (attempt == MAX_RETRY_ATTEMPTS)
                        throw;
                    
                    await Task.Delay(RETRY_DELAY_MS * attempt);
                }
            }
        }

        #region Leave Crediting Logic

        public async Task CreditLeaves()
        {
            using var scope = _serviceScopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<HRMSContext>();

            try
            {
                var currentMonth = DateTime.UtcNow.Month;
                var currentYear = DateTime.UtcNow.Year;

                var leavePolicies = await dbContext.tblLeavePolicies
                    .Include(lp => lp.LeaveType)
                    .ToDictionaryAsync(lp => lp.LeaveType.LeaveTypeName);

                var employees = await dbContext.tblEmployees
                    .Where(e => e.Ecode != null)
                    .Select(e => new { e.EmployeeId, e.GENDER })
                    .ToListAsync();

                var leaveBalances = await dbContext.tblEmployeeLeaveBalances
                    .ToDictionaryAsync(lb => lb.EmployeeId);

                foreach (var batch in employees.Chunk(BATCH_SIZE))
                {
                    foreach (var employee in batch)
                    {
                        try
                        {
                            if (!leaveBalances.TryGetValue(employee.EmployeeId, out var leaveBalance))
                            {
                                leaveBalance = new tblEmployeeLeaveBalance
                                {
                                    EmployeeId = employee.EmployeeId
                                };
                                dbContext.tblEmployeeLeaveBalances.Add(leaveBalance);
                                leaveBalances[employee.EmployeeId] = leaveBalance;
                            }

                            if (leaveBalance.LastCreditedMonth?.Month == currentMonth &&
                                leaveBalance.LastCreditedMonth?.Year == currentYear)
                            {
                                continue;
                            }

                            UpdateLeaveBalances(leaveBalance, leavePolicies, employee.GENDER);
                            leaveBalance.LastUpdatedOn = DateTime.UtcNow;
                            leaveBalance.LastCreditedMonth = DateTime.UtcNow;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Error processing employee {EmployeeId}", employee.EmployeeId);
                        }
                    }

                    await dbContext.SaveChangesAsync();
                }

                _logger.LogInformation("Leave crediting completed successfully");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in leave credit process");
                throw;
            }
        }

        private void UpdateLeaveBalances(tblEmployeeLeaveBalance leaveBalance, 
            Dictionary<string, tblLeavePolicy> leavePolicies, string employeeGender)
        {
            if (leavePolicies.TryGetValue("Sick Leave", out var sickPolicy))
                leaveBalance.SickLeaveBalance += GetLeaveCredit(sickPolicy, employeeGender) ?? 0;

            if (leavePolicies.TryGetValue("Paternity Leave", out var paternityPolicy))
                leaveBalance.PaternityLeaveBalance += GetLeaveCredit(paternityPolicy, employeeGender) ?? 0;

            if (leavePolicies.TryGetValue("Maternity Leave", out var maternityPolicy))
                leaveBalance.MaternityLeaveBalance += GetLeaveCredit(maternityPolicy, employeeGender) ?? 0;
        }

        private static decimal? GetLeaveCredit(tblLeavePolicy policy, string employeeGender)
        {
            if (policy.ApplicableFor == "Male" && employeeGender != "Male" ||
                policy.ApplicableFor == "Female" && employeeGender != "Female")
            {
                return 0m;
            }

            return policy.LeavesPerMonth ?? policy.MaxLeavesPerYear ?? 0m;
        }

        #endregion

        #region Attendance Refresh Logic

        private async Task RefreshAttendance()
        {
            using var scope = _serviceScopeFactory.CreateScope();
            try
            {
                var attendanceService = scope.ServiceProvider.GetRequiredService<IEmpAttendanceService>();
                await attendanceService.FetchAndSavePunchesAsync();
                _logger.LogInformation("Attendance data refreshed successfully");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error refreshing attendance data");
                throw;
            }
        }

        #endregion
    }
}
