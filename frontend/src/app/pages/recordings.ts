import { Component, OnDestroy, OnInit, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiService } from '../core/api.service';
import { AnalysisInfo, AUDIO_QUALITY, Participant, Recording, Stimulus, VISIT_TYPES, Visit } from '../core/models';
import { ToastService } from '../core/toast.service';
import { IconComponent } from '../shared/icon.component';
import { Empty, Modal, StatusBadge, fmtDate, fmtDateTime, fmtDuration } from '../shared/ui';

@Component({
  selector: 'app-recordings',
  imports: [FormsModule, RouterLink, IconComponent, Modal, Empty, StatusBadge],
  template: `
    <div class="page">
      <div class="page-head">
        <div><h1>Ses kayıtları</h1><p>Yükleyin, analiz ettirin ve anotasyona açın. AI çıktıları yalnızca aday ölçümdür.</p></div>
        <button class="btn primary" (click)="openUpload()"><app-icon name="upload" /> Kayıt yükle</button>
      </div>

      <div class="card" style="margin-bottom:16px">
        <div class="form-grid">
          <label class="field">Katılımcı
            <select class="input" [ngModel]="pid()" (ngModelChange)="pickParticipant($event)">
              <option value="">Tümü</option>
              @for (p of participants(); track p.id) { <option [value]="p.id">{{ p.participantCode }}</option> }
            </select>
          </label>
          <label class="field">Ziyaret
            <select class="input" [ngModel]="vid()" (ngModelChange)="pickVisit($event)" [disabled]="!pid() && !vid()">
              <option value="">Tümü</option>
              @for (v of visits(); track v.id) { <option [value]="v.id">{{ vt[v.visitType] }} · {{ d(v.actualDate || v.scheduledDate) }}</option> }
              @if (vid() && !hasVisit()) { <option [value]="vid()">Seçili ziyaret</option> }
            </select>
          </label>
        </div>
      </div>

      <div class="card flush">
        @if (loading()) { <div style="padding:20px"><div class="skeleton" style="height:120px"></div></div> }
        @else if (!recs().length) { <app-empty icon="mic" text="Kayıt bulunamadı" /> }
        @else {
          <div class="table-wrap"><table class="table">
            <thead><tr><th>Kayıt</th><th>Süre</th><th>Kalite</th><th>Analiz</th><th>Eklenme</th><th class="right">İşlem</th></tr></thead>
            <tbody>
              @for (r of recs(); track r.id) {
                <tr>
                  <td><span class="mono">{{ r.id.slice(0, 8) }}</span><br><span class="muted">Uyarıcı v{{ r.stimulusVersion }}</span></td>
                  <td>{{ dur(r.recordingDurationSeconds) }}</td>
                  <td>{{ q[r.audioQuality] }}</td>
                  <td><app-status [status]="r.analysisStatus" />
                    @if (r.analysisError) { <br><span class="muted" style="font-size:.78rem" [title]="r.analysisError">{{ r.analysisError.slice(0, 40) }}</span> }</td>
                  <td class="muted">{{ r.analyzedAt ? dt(r.analyzedAt) : '-' }}</td>
                  <td class="right"><div class="row" style="justify-content:flex-end;gap:6px">
                    <a class="btn sm" [routerLink]="['/annotate', r.id]" title="Anotasyon"><app-icon name="tag" /></a>
                    <button class="btn sm" (click)="showAnalysis(r)" [disabled]="r.analysisStatus !== 3" title="Ölçümleri gör"><app-icon name="eye" /></button>
                    <span class="pop-wrap">
                      <button class="btn sm" (click)="analyze(r)" [disabled]="!r.hasAudio"
                        [title]="r.analysisStatus === 1 ? 'Kuyrukta: tekrar gönder' : r.analysisStatus === 2 ? 'Çalışıyor: bitince yeniden çalıştır' : r.analysisStatus === 3 ? 'Yeniden analiz et' : 'Analiz et'">
                        <app-icon [name]="r.analysisStatus === 3 || r.analysisStatus === 1 || r.analysisStatus === 2 ? 'refresh' : 'play'" /></button>
                      @if (note()?.id === r.id) {
                        <div class="pop-note" [class]="'pop-note ' + note()!.kind" role="status"><b>{{ note()!.title }}</b>{{ note()!.text }}</div>
                      }
                    </span>
                    <button class="btn sm danger" (click)="del.set(r)" title="Sil"><app-icon name="trash" /></button>
                  </div></td>
                </tr>
              }
            </tbody>
          </table></div>
        }
      </div>
    </div>

    @if (upOpen()) {
      <app-modal title="Ses kaydı yükle" (close)="upOpen.set(false)">
        <form id="uf" (ngSubmit)="upload()" class="form-grid">
          <label class="field">Katılımcı *
            <select class="input" name="p" [ngModel]="uf.pid" (ngModelChange)="uploadParticipant($event)" required>
              <option value="" disabled>Seçin…</option>
              @for (p of participants(); track p.id) { <option [value]="p.id">{{ p.participantCode }}{{ p.consentGivenAt && !p.consentWithdrawnAt ? '' : ' (onam yok)' }}</option> }
            </select>
          </label>
          <label class="field">Ziyaret *
            <select class="input" name="v" [(ngModel)]="uf.visitId" required [disabled]="!uf.pid">
              <option value="" disabled>Seçin…</option>
              @for (v of uploadVisits(); track v.id) { <option [value]="v.id">{{ vt[v.visitType] }} · {{ d(v.actualDate || v.scheduledDate) }}</option> }
            </select>
          </label>
          @if (uf.pid && !uploadVisits().length) {
            <div class="notice warn wide">Bu katılımcının henüz ziyareti yok.
              <button class="btn sm" type="button" (click)="quickVisit()" [disabled]="!stimuli().length">Başlangıç ziyareti oluştur</button></div>
          }
          <label class="field">Uyarıcı *
            <select class="input" name="s" [ngModel]="uf.stimulusId" (ngModelChange)="pickStimulus($event)" required>
              <option value="" disabled>Seçin…</option>
              @for (s of stimuli(); track s.id) { <option [value]="s.id">{{ s.stimulusId }} v{{ s.version }}</option> }
            </select>
          </label>
          <label class="field">Yönerge sürümü *<input class="input" name="i" [(ngModel)]="uf.instructionVersion" required /></label>
          <div class="field wide">Ses dosyası *
            <label class="dropzone" [class.has-file]="file">
              <input name="f" type="file" accept=".wav,.mp3,.m4a,.ogg,.flac,.webm,audio/*" (change)="pickFile($event)" required />
              <app-icon [name]="file ? 'mic' : 'upload'" [size]="28" />
              @if (file) {
                <b>{{ file.name }}</b>
                <span class="muted">{{ (file.size / 1048576).toFixed(1) }} MB@if (uf.duration) { · {{ dur(uf.duration) }} }</span>
                <span class="muted">Değiştirmek için tıklayın veya başka dosya bırakın</span>
              } @else {
                <b>Dosyayı buraya sürükleyin veya seçmek için tıklayın</b>
                <span class="muted">wav, mp3, m4a, ogg, flac, webm · en fazla 200 MB</span>
              }
            </label>
          </div>
          @if (!stimuli().length) { <div class="notice warn wide">Önce <a routerLink="/research">Araştırma</a> sayfasında protokol ve uyarıcı ekleyin.</div> }
          @if (progress() !== null) { <div class="progress wide"><i [style.width.%]="progress()"></i></div> }
        </form>
        <ng-container footer>
          <button class="btn" (click)="upOpen.set(false)" [disabled]="busy()">Vazgeç</button>
          <button class="btn primary" type="submit" form="uf" [disabled]="busy() || !file || !uf.visitId || !uf.stimulusId || !uf.instructionVersion">
            @if (busy()) { <app-icon name="refresh" class="spin" /> } Yükle
          </button>
        </ng-container>
      </app-modal>
    }

    @if (ana()) {
      <app-modal title="Analiz sonucu (aday ölçümler)" [wide]="true" (close)="ana.set(null)">
        <div class="notice warn" style="margin-bottom:14px">Bu değerler otomatik üretilmiş adaylardır; klinik olarak doğrulanmış etiket değildir.</div>
        @if (anaRec()?.transcriptText) { <h3 style="margin-bottom:6px">Transkript</h3><p class="card" style="background:var(--surface-2);margin-bottom:16px;white-space:pre-wrap">{{ anaRec()!.transcriptText }}</p> }
        <div class="table-wrap"><table class="table">
          <thead><tr><th>Özellik</th><th class="right">Değer</th><th>Aday</th></tr></thead>
          <tbody>@for (m of ana()!.measurements; track m.featureName) {
            <tr><td class="mono">{{ m.featureName }}</td><td class="right"><b>{{ m.numericValue ?? m.textValue ?? '-' }}</b></td><td>@if (m.isCandidateAnnotation) { <span class="badge warn">aday</span> }</td></tr>
          }</tbody>
        </table></div>
      </app-modal>
    }

    @if (del()) {
      <app-modal title="Kaydı sil" (close)="del.set(null)">
        <p>Ses dosyası ve transkript kalıcı olarak silinecek. Devam edilsin mi?</p>
        <ng-container footer><button class="btn" (click)="del.set(null)">Vazgeç</button><button class="btn danger" (click)="remove()"><app-icon name="trash" /> Sil</button></ng-container>
      </app-modal>
    }`
})
export class RecordingsPage implements OnInit, OnDestroy {
  visit = input<string>(); // ?visit=<id> via withComponentInputBinding
  participant = input<string>(); // ?participant=<id>: with it the page knows the owner of the visit at once
  private api = inject(ApiService);
  private toast = inject(ToastService);

  participants = signal<Participant[]>([]);
  visits = signal<Visit[]>([]);
  uploadVisits = signal<Visit[]>([]);
  stimuli = signal<Stimulus[]>([]);
  recs = signal<Recording[]>([]);
  pid = signal(''); vid = signal('');
  loading = signal(true);
  upOpen = signal(false); busy = signal(false); progress = signal<number | null>(null);
  ana = signal<AnalysisInfo | null>(null); anaRec = signal<Recording | null>(null);
  del = signal<Recording | null>(null);
  vt = VISIT_TYPES; q = AUDIO_QUALITY; d = fmtDate; dur = fmtDuration; dt = fmtDateTime;
  uf: any = {}; file: File | null = null;
  private timer: any;

  hasVisit = () => this.visits().some(v => v.id === this.vid());

  ngOnInit() {
    this.api.participants().subscribe({ next: v => { this.participants.set(v); this.findOwner(v); }, error: e => this.toast.err(e) });
    if (this.visit()) this.vid.set(this.visit()!);
    this.load();
    this.timer = setInterval(() => { if (this.recs().some(r => r.analysisStatus === 1 || r.analysisStatus === 2)) this.load(true); }, 4000);
  }
  ngOnDestroy() { clearInterval(this.timer); }

  // Opened from a visit (?visit=): the participant is known, so the upload dialog starts with participant and visit already chosen.
  private findOwner(all: { id: string }[]) {
    const v = this.visit();
    if (!v || this.pid()) return;
    const set = (pid: string, list: Visit[]) => { this.pid.set(pid); this.visits.set(list); this.uploadVisits.set(list); };
    const known = this.participant();
    const tryNext = (i: number) => {
      const pid = known ?? all[i]?.id;
      if (!pid) return;
      this.api.visits(pid).subscribe({
        next: list => { if (list.some(x => x.id === v)) set(pid, list); else if (!known) tryNext(i + 1); },
        error: () => { if (!known) tryNext(i + 1); }
      });
    };
    tryNext(0);
  }

  load(quiet = false) {
    if (!quiet) this.loading.set(true);
    this.api.recordings(this.vid() || undefined).subscribe({
      next: v => { this.recs.set(v); this.loading.set(false); },
      error: e => { this.loading.set(false); if (!quiet) this.toast.err(e); }
    });
  }
  pickParticipant(id: string) {
    this.pid.set(id); this.vid.set(''); this.visits.set([]);
    if (id) this.api.visits(id).subscribe({ next: v => this.visits.set(v), error: e => this.toast.err(e) });
    this.load();
  }
  pickVisit(id: string) { this.vid.set(id); this.load(); }

  // The note appears under the button that was pressed, so it is clear which recording was sent and what happens next.
  note = signal<{ id: string; kind: 'ok' | 'warn'; title: string; text: string } | null>(null);
  private noteTimer?: ReturnType<typeof setTimeout>;
  analyze(r: Recording) {
    const was = r.analysisStatus;
    this.api.analyze(r.id).subscribe({
      next: () => {
        this.note.set(was === 1 ? { id: r.id, kind: 'warn', title: 'Zaten kuyrukta', text: 'Yeniden gönderildi. AI sunucusu (Kaggle) boşalınca otomatik başlar; sunucu açılırken birkaç dakika sürebilir.' }
          : was === 2 ? { id: r.id, kind: 'warn', title: 'Şu an çalışıyor', text: 'Bu çalışma bitince analiz bir kez daha otomatik yapılacak.' }
          : { id: r.id, kind: 'ok', title: 'Analiz başlatıldı', text: 'Kayıt kuyruğa alındı. Sıra gelince AI sunucusu işler; durumu bu satırdaki rozetten izleyebilirsiniz.' });
        clearTimeout(this.noteTimer); this.noteTimer = setTimeout(() => this.note.set(null), 8000);
        this.load(true);
      },
      error: e => this.toast.err(e)
    });
  }
  showAnalysis(r: Recording) {
    this.api.analysis(r.id).subscribe({ next: a => { this.anaRec.set(r); this.ana.set(a); }, error: e => this.toast.err(e) });
  }
  remove() {
    const r = this.del()!;
    this.api.deleteRecording(r.id).subscribe({ next: () => { this.del.set(null); this.toast.ok('Kayıt silindi'); this.load(); }, error: e => this.toast.err(e) });
  }

  openUpload() {
    this.uf = { pid: this.pid(), visitId: this.vid(), stimulusId: '', instructionVersion: '1', stimulusVersion: '', duration: 0 };
    this.file = null; this.progress.set(null);
    this.uploadVisits.set(this.visits());
    this.upOpen.set(true);
    this.api.stimuli().subscribe({ next: v => this.stimuli.set(v), error: e => this.toast.err(e) });
  }
  uploadParticipant(id: string) {
    this.uf.pid = id; this.uf.visitId = ''; this.uploadVisits.set([]);
    this.api.visits(id).subscribe({ next: v => this.uploadVisits.set(v), error: e => this.toast.err(e) });
  }
  // ponytail: protocol taken from the first stimulus; pick another visit type/protocol on the participant page.
  quickVisit() {
    const protocolId = this.stimuli()[0]?.protocolId;
    if (!protocolId) return;
    this.api.createVisit({ participantId: this.uf.pid, protocolId, visitType: 0 }).subscribe({
      next: v => this.api.visits(this.uf.pid).subscribe(list => { this.uploadVisits.set(list); this.uf.visitId = v.id; this.toast.ok('Ziyaret oluşturuldu'); }),
      error: e => this.toast.err(e)
    });
  }
  pickStimulus(id: string) { this.uf.stimulusId = id; this.uf.stimulusVersion = this.stimuli().find(s => s.id === id)?.version ?? ''; }
  pickFile(ev: Event) {
    this.file = (ev.target as HTMLInputElement).files?.[0] ?? null;
    this.uf.duration = 0;
    if (!this.file) return;
    // Read duration from the file itself so the researcher does not type it.
    const url = URL.createObjectURL(this.file);
    const a = new Audio(url);
    a.onloadedmetadata = () => { this.uf.duration = isFinite(a.duration) ? a.duration : 0; URL.revokeObjectURL(url); };
    a.onerror = () => URL.revokeObjectURL(url);
  }

  upload() {
    if (!this.file) return;
    const f = new FormData();
    f.append('file', this.file);
    f.append('visitId', this.uf.visitId);
    f.append('stimulusId', this.uf.stimulusId);
    f.append('stimulusVersion', this.uf.stimulusVersion || '1');
    f.append('instructionVersion', this.uf.instructionVersion);
    f.append('recordingDurationSeconds', String(this.uf.duration || 0));
    this.busy.set(true); this.progress.set(40);
    this.api.upload(f).subscribe({
      next: r => {
        this.busy.set(false); this.upOpen.set(false);
        this.toast.ok('Kayıt yüklendi');
        this.api.analyze(r.id).subscribe({ next: () => { this.toast.show('Analiz otomatik başlatıldı'); this.load(true); }, error: () => {} });
        this.load();
      },
      error: e => { this.busy.set(false); this.progress.set(null); this.toast.err(e?.status === 409 ? 'Bu katılımcının aktif onamı yok; önce onam kaydedin.' : e); }
    });
  }
}
