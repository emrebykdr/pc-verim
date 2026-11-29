# PC Verim

[English](README.md)

Bilgisayarı tanıyıp neyin yer kapladığını, neyin boşa RAM/CPU yediğini ve neyin güncel olmadığını gösteren Windows masaüstü uygulaması. C# / WPF / .NET 10.

## İndirme

[Releases](../../releases) sayfasından `PcVerim.exe` dosyasını indir. Kurulum gerekmez. [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) kurulu olmalı; yoksa Windows ilk açılışta indirme bağlantısını gösterir.

Windows 11'de test edildi.

Normal kullanıcı olarak açılır. Windows Temp, Windows Update önbelleği ve hizmet ayarları için sol alttaki **Yönetici olarak aç** düğmesini kullan.

## Kaynaktan derleme

.NET 10 SDK gerekir.

```powershell
dotnet publish -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -p:DebugType=none -o publish
.\publish\PcVerim.exe
```

## Sayfalar

| Sayfa | Ne yapar |
|---|---|
| Genel bakış | Canlı CPU/RAM/disk/güç durumu, donanım özeti ve öncelik sırasına göre yapılacaklar listesi (güç planı, tek kanal RAM, dolu disk, eski sürücü, sorunlu aygıt, açılış yükü vb.) |
| Asistan | Claude ile çalışır. **Yer aç**: kurulu uygulamaları inceler, işine yaramayanları seçer ve her biri için "kaldırayım mı?" diye sorar. **RAM ve CPU**: makineye özel yapılacaklar listesi; açılış programı kapatma, hizmeti elle başlatma, güç planı, işlem kapatma gibi adımları tek tıkla uygular. **Sohbet**: bilgisayarla ilgili serbest soru |
| Depolama | **Hızlı temizlik**: geçici dosyalar, tarayıcı ve geliştirici önbellekleri (npm, pip, uv, NuGet, Gradle…). **Disk analizi**: klasör ağacında yerin nereye gittiği ve 50 MB üstü dosyalar. **Proje çöpü**: projelerdeki node_modules, bin/obj, .venv, build gibi yeniden üretilebilen klasörler |
| Uygulamalar | Kurulu tüm programlar; boyut, kurulum tarihi, son açılma zamanı ve kaldırma önerisi |
| Çalışan işlemler | Programa göre gruplanmış canlı CPU/RAM kullanımı, işlem sonlandırma, WSL'yi kapatma |
| Açılışta başlayanlar | Windows açılırken başlayan programları aç/kapat (Görev Yöneticisi ile aynı yöntem) |
| Arka plan hizmetleri | Microsoft dışı otomatik başlayan hizmetler; "Elle başlasın" ile açılış yükünü azaltma |
| Sürücüler | Ekran kartı sürücü yaşı, sorunlu aygıtlar, Windows Update'te bekleyen sürücüler, tüm sürücü listesi |

## Asistan (Claude)

Asistan isteğe bağlı. Kullanmasan da diğer sayfalar tam çalışır. İki bağlantı yolu var, Asistan → Ayarlar'dan seçilir:

- **Claude Code ile (abonelik)**: Bilgisayarda Claude Code kuruluysa onu arayüzsüz modda (`claude -p --safe-mode --tools ""`) çalıştırır; giriş yapılmış Claude hesabını kullanır, API anahtarı gerekmez. `--safe-mode` kullanıcının eklentilerini/hook'larını yüklemez, `--tools ""` modelin araç kullanmasını kapatır. Claude Code 2.1.280'den eskiyse en yeni modeli tanımaz; uygulama o zaman CLI'nin `opus` modeline düşer ve `claude update` önerir.
- **API anahtarı ile**: console.anthropic.com → API Keys. Anahtar, DPAPI ile senin Windows hesabına özel şifrelenip `%LOCALAPPDATA%\PcVerim\settings.json` içinde saklanır. `ANTHROPIC_API_KEY` ortam değişkeni de çalışır.

- Model `claude-opus-5-5`. Analizler yapılandırılmış JSON çıktısı ister; model yalnızca uygulamanın verdiği kimliklerle (a0, p3, s2…) öneri yapar.
- Model hiçbir şeyi kendisi silmez ya da değiştirmez. Her kaldırma ve ayar değişikliği senin onayınla kod tarafından yapılır. Sistem bileşenleri ve Windows'un kritik işlemleri hiç önerilmez.
- Gönderilen veri: uygulama adları/boyutları/tarihleri, çalışan program adları, açılış ve hizmet listesi, donanım bilgisi ve istersen bilgisayarı nasıl kullandığına dair yazdığın not. Klasör yolları ve dosya içerikleri gönderilmez.
- Kod: `Services/Ai/` (ClaudeAssistant, ClaudeCliAssistant, MachineContext, AiSettings), `Views/AssistantView`.

## Güvenlik

- Hiçbir şey sormadan silinmez; her temizlikte ne kadar yer açılacağı gösterilir ve onay istenir.
- Hızlı temizlik sadece önbellek klasörlerinin içini boşaltır; kullanımdaki dosyaları atlar. Geçici dosyalarda son 24 saatte değişenlere dokunmaz.
- Disk analizinden silinen dosyalar Geri Dönüşüm Kutusu'na gider. Windows ve Program Files içindeki dosyalar ile sayfa/hazırda bekletme dosyaları silinemez.
- Proje çöpü kalıcı siler (node_modules gibi klasörler çöpe sığmayacak kadar büyük olabiliyor); kaynak kodlara dokunmaz.
- Açılış programlarını kapatmak programı silmez, istendiğinde geri açılır.
- Windows'un çalışması için gereken işlemler sonlandırılamaz.

## Klasör yapısı

```
Helpers/   P/Invoke, WMI, dosya işlemleri, biçimlendirme
Services/  Veri toplama ve öneri kuralları (Advisor.cs)
Views/     Sayfalar
Themes/    Koyu tema
```

## Lisans

[MIT](LICENSE)
