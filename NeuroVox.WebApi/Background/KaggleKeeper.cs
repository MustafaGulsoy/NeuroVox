using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NeuroVox.Domain.Entities;
using NeuroVox.Domain.Enums;
using NeuroVox.Persistence.Contexts;
using NeuroVox.WebApi.Services;

namespace NeuroVox.WebApi.Background
{
    // Keeps Kaggle capacity matched to the work: kernels run only on demand (queued work, or a stats/prediction request) and exit by themselves after
    // NeuroVox:KaggleIdleMinutes (20) idle; more start when jobs pile up. Accounts take turns (least recently started first, GPU-capable first). Accounts out of GPU quota run CPU-only kernels,
    // so work keeps moving; when nothing is online, jobs simply wait in the queue until a kernel registers.
    public class KaggleKeeper(IServiceScopeFactory scopes, AiHostPool pool, SecretProtector protector, IKaggleClient kaggle, IConfiguration config, ILogger<KaggleKeeper> log) : BackgroundService
    {
        private static readonly TimeSpan StartWindow = TimeSpan.FromMinutes(15), ErrorBackoff = TimeSpan.FromMinutes(30), NeedsUserFix = TimeSpan.FromHours(6),   // only the account owner can fix a missing phone verification
             Diagnose = TimeSpan.FromMinutes(2), HandoffAfter = TimeSpan.FromHours(7.9);
        private static readonly Regex QuotaText = new("quota|accelerator|gpu", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(20), ct);
            while (!ct.IsCancellationRequested)
            {
                try { await TickAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Kaggle keeper tick failed"); }
                await Task.Delay(TimeSpan.FromSeconds(60), ct);
            }
        }

        private static bool Allowed(KaggleAccount a, DateTime now) => a.Enabled && (a.ResumeAtUtc is null || a.ResumeAtUtc <= now);

        private static bool Starting(KaggleAccount a) =>
            a.LastError is null && a.LastHeartbeatUtc is null && a.LastConnectAttemptUtc is { } t && DateTime.UtcNow - t < StartWindow;

        public async Task TickAsync(CancellationToken ct)
        {
            if (!protector.Enabled) return;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NeuroVoxDbContext>();
            var now = DateTime.UtcNow;
            var week = pool.WeekStart(now);
            var accounts = await db.KaggleAccounts.IgnoreQueryFilters().Where(a => a.RowIsActive).ToListAsync(ct);

            foreach (var a in accounts.Where(a => a.QuotaWeekStartUtc != week))
            {
                a.QuotaWeekStartUtc = week; a.GpuSecondsThisWeek = 0; a.GpuExhaustedUntilUtc = null;
            }
            foreach (var a in accounts.Where(a => Starting(a) && now - a.LastConnectAttemptUtc > Diagnose))
                await DiagnoseAsync(a, week, ct);
            // Started long ago and still never registered: keep the end of its log as the error, so the reason is visible and the retry backs off.
            foreach (var a in accounts.Where(a => a.LastError is null && a.LastHeartbeatUtc is null && a.LastConnectAttemptUtc is { } t && now - t > StartWindow))
            {
                if (a.RunningOnGpu)
                {
                    // A GPU kernel that Kaggle never started (GPU queue is full): stop waiting for a GPU for a while, the next start is CPU-only.
                    a.GpuExhaustedUntilUtc = now.AddHours(2);
                    log.LogWarning("Kaggle keeper: {User} GPU kernel did not register in {Min} min, next start runs on CPU", a.Username, StartWindow.TotalMinutes);
                    continue;
                }
                var log2 = await kaggle.GetLogAsync(a.Username, protector.Unprotect(a.EncryptedApiKey, "kaggle:" + a.Id), AiHostPool.KernelSlug, 400, ct);
                a.LastError = "Kernel 15 dk içinde kayıt olmadı. Log sonu: " + (string.IsNullOrWhiteSpace(log2) ? "(boş, kernel hâlâ kuyrukta olabilir)" : string.Join(' ', log2.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)));
                if (a.LastError.Length > 450) a.LastError = a.LastError[..450];
            }
            // Switched off or scheduled for later: shut a running kernel down (its next heartbeat is answered 410).
            var cooling = new HashSet<Guid>();   // stopped this tick: the old kernel needs a heartbeat to notice, so no restart before the next tick
            foreach (var a in accounts.Where(a => !Allowed(a, now) && (AiHostPool.IsOnline(a) || a.LastConnectAttemptUtc != null)))
                AiHostPool.Stop(a);
            // Kernels running older AI code are replaced as soon as they are idle; the next tick starts the new version.
            if (config.GetValue("NeuroVox:KaggleAutoUpdate", true))
                foreach (var a in accounts.Where(a => Allowed(a, now) && AiHostPool.IsOnline(a) && a.KernelVersion != AiHostPool.CurrentVersion && !pool.IsBusy(a.Id)))
                {
                    log.LogInformation("Kaggle keeper: {User} runs an old kernel version, restarting", a.Username);
                    AiHostPool.Stop(a);
                    cooling.Add(a.Id);
                }
            await db.SaveChangesAsync(ct);

            var alwaysOn = config.GetValue("NeuroVox:KaggleAlwaysOn", false);
            var maxParallel = Math.Max(1, config.GetValue("NeuroVox:KaggleMaxParallel", 2));

            foreach (var tenant in accounts.Where(a => Allowed(a, now)).GroupBy(_ => 0))   // one system-wide pool shared by all institutions
            {
                var pending = await db.SpeechRecordings.IgnoreQueryFilters().CountAsync(r => !r.RowIsDeleted
                                  && (r.AnalysisStatus == AnalysisStatus.Queued || r.AnalysisStatus == AnalysisStatus.Running), ct)
                              + await db.TrainingRuns.IgnoreQueryFilters().CountAsync(r => !r.RowIsDeleted
                                  && (r.Status == AnalysisStatus.Queued || r.Status == AnalysisStatus.Running), ct);
                var demanded = now - pool.DemandUtc < TimeSpan.FromMinutes(3);   // a stats/prediction call found no host
                var desired = Math.Min(tenant.Count(), pending == 0 ? (alwaysOn || demanded ? 1 : 0) : Math.Clamp((pending + 1) / 2, 1, maxParallel));
                // A kernel close to Kaggle's session limit no longer counts: its replacement starts on another account while it still serves.
                var aging = tenant.Count(a => AiHostPool.IsOnline(a) && a.KernelStartedUtc is { } k && now - k > HandoffAfter);
                if (tenant.Count(a => AiHostPool.IsOnline(a) || Starting(a)) - aging >= desired) continue;

                var pick = tenant.Where(a => !cooling.Contains(a.Id) && !AiHostPool.IsOnline(a) && !Starting(a)
                                             && (a.LastError is null || now - a.LastConnectAttemptUtc > (a.LastError.Contains("telefon doğrulaması") ? NeedsUserFix : ErrorBackoff)))
                    // Rotation: accounts that can still use the GPU first, and among them the one started longest ago.
                    .OrderByDescending(pool.ShouldUseGpu).ThenBy(a => a.LastConnectAttemptUtc ?? DateTime.MinValue).FirstOrDefault();
                if (pick is null) continue;

                var gpu = pool.ShouldUseGpu(pick);
                var err = await pool.ConnectAsync(pick.Id, gpu, ct);
                log.LogInformation("Kaggle keeper: started {User} ({Mode}), pending={Pending}, error={Err}", pick.Username, gpu ? "gpu" : "cpu", pending, err);
            }
        }

        // A kernel that never registered: ask Kaggle why (quota, crash) so the next attempt can pick CPU mode or another account.
        private async Task DiagnoseAsync(KaggleAccount a, DateTime week, CancellationToken ct)
        {
            var st = await kaggle.GetStatusAsync(a.Username, protector.Unprotect(a.EncryptedApiKey, "kaggle:" + a.Id), AiHostPool.KernelSlug, ct);
            if (st is not { } s || s.Status is "queued" or "running" or "new_script" or "unknown") return;
            var msg = string.IsNullOrWhiteSpace(s.Failure) ? $"kernel {s.Status} (kayıt başlamadan bitti)" : s.Failure;
            if (msg.Contains("KAGGLE_INTERNET_OFF") || msg.Contains("name resolution"))
                msg = "Kernel internete erişemiyor: Kaggle hesabında telefon doğrulaması gerekli (kaggle.com/settings)";
            a.LastError = msg.Length > 300 ? msg[..300] : msg;
            if (a.RunningOnGpu && QuotaText.IsMatch(msg)) a.GpuExhaustedUntilUtc = week.AddDays(7);
        }
    }
}
