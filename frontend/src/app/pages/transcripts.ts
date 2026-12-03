import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiService } from '../core/api.service';
import { Corrections, ReplaceResult } from '../core/models';
import { ToastService } from '../core/toast.service';

@Component({
  selector: 'app-transcripts',
  imports: [FormsModule, RouterLink],
  template: `
    <div class="page">
      <div class="page-head"><div><h1>Metin düzeltme</h1><p>Tüm transkriptlerde toplu bul-değiştir ve tanıyıcının hatalarının dökümü. Her değişiklik kayıt geçmişine yazılır, düzeltilen metin ölçümlere girer.</p></div></div>

      <section class="card">
        <header><h2>Toplu bul-değiştir</h2></header>
        <div class="row" style="gap:10px;flex-wrap:wrap">
          <input class="input" [(ngModel)]="find" name="f" placeholder="Aranan" style="min-width:200px">
          <input class="input" [(ngModel)]="repl" name="r" placeholder="Yerine" style="min-width:200px">
          <label><input type="checkbox" [(ngModel)]="whole" name="w"> Tam kelime</label>
          <label><input type="checkbox" [(ngModel)]="matchCase" name="c"> Büyük/küçük harf duyarlı</label>
          <button class="btn" (click)="run(false)" [disabled]="!find.trim() || busy()">Önizle</button>
        </div>
        @if (result(); as r) {
          <p style="margin-top:12px"><b>{{ r.replacements }}</b> değişiklik, <b>{{ r.recordings }}</b> kayıtta @if (r.applied) { <span class="badge ok">uygulandı</span> }</p>
          @for (i of r.items; track i.id) {
            <div style="margin:4px 0"><a [routerLink]="['/annotate', i.id]">{{ i.id.slice(0, 8) }}</a> · {{ i.count }}× <span class="muted">{{ i.samples.join('  |  ') }}</span></div>
          }
          @if (!r.applied && r.recordings) {
            <div class="row" style="gap:10px;margin-top:10px">
              <label><input type="checkbox" [(ngModel)]="reanalyze" name="re"> Uygulayınca ölçümleri yeniden hesapla</label>
              <button class="btn primary" (click)="run(true)" [disabled]="busy()">{{ r.recordings }} kayıtta uygula</button>
            </div>
          }
        }
      </section>

      <section class="card" style="margin-top:16px">
        <header><h2>Tanıyıcı hataları</h2></header>
        @if (cor(); as c) {
          @if (!c.recordings) { <p class="muted">Henüz hem tanıyıcı metni hem düzeltilmiş metni olan kayıt yok. Bir transkripti düzeltip kaydedin, analiz yeniden çalışınca karşılaştırma burada görünür.</p> }
          @else {
            <p>{{ c.recordings }} kayıt · kelime hata oranı <b>@if (c.wer != null) { %{{ (c.wer * 100).toFixed(1) }} }</b> · {{ c.substitutions }} yanlış kelime, {{ c.deletions }} fazla kelime, {{ c.insertions }} eksik kelime</p>
            <div class="table-wrap"><table class="table"><thead><tr><th>Tür</th><th>Tanıyıcı</th><th>Doğrusu</th><th>Adet</th><th>Kayıt</th></tr></thead>
              <tbody>@for (t of c.top; track $index) { <tr><td>{{ kind(t.kind) }}</td><td>{{ t.from || '—' }}</td><td>{{ t.to || '—' }}</td><td>{{ t.count }}</td><td>{{ t.recordings }}</td></tr> }</tbody></table></div>
          }
        }
      </section>
    </div>`
})
export class TranscriptsPage implements OnInit {
  private api = inject(ApiService);
  private toast = inject(ToastService);
  find = ''; repl = ''; whole = true; matchCase = false; reanalyze = true;
  busy = signal(false);
  result = signal<ReplaceResult | null>(null);
  cor = signal<Corrections | null>(null);
  kind = (k: string) => ({ sub: 'Yanlış kelime', del: 'Fazla kelime', ins: 'Eksik kelime' } as Record<string, string>)[k] ?? k;
  ngOnInit() { this.loadCor(); }
  loadCor() { this.api.corrections().subscribe({ next: c => this.cor.set(c), error: e => this.toast.err(e) }); }
  run(apply: boolean) {
    this.busy.set(true);
    this.api.replaceText({ find: this.find, replace: this.repl, wholeWord: this.whole, matchCase: this.matchCase, apply, reanalyze: apply && this.reanalyze }).subscribe({
      next: r => { this.busy.set(false); this.result.set(r); if (apply) { this.toast.ok('Değişiklikler uygulandı'); this.loadCor(); } },
      error: e => { this.busy.set(false); this.toast.err(e); }
    });
  }
}
