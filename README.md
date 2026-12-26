# 🎹 Cloud Piano Studio

![.NET 9](https://img.shields.io/badge/.NET-9.0%20Windows-512BD4?style=flat-square&logo=dotnet)
![C#](https://img.shields.io/badge/Language-C%23-239120?style=flat-square&logo=csharp)
![WPF](https://img.shields.io/badge/UI-WPF%20%2B%20SkiaSharp-0078D4?style=flat-square)
![Audio](https://img.shields.io/badge/Audio-NAudio%20WASAPI%20Pro%20Audio-EBB95E?style=flat-square)

**Cloud Piano Studio**, Windows için C# (.NET 9), WPF, SkiaSharp ve NAudio ile geliştirilmiş; ultra düşük gecikmeli, 60 FPS donanım görünümlü, tamamen özelleştirilebilir profesyonel masaüstü konser piyanosu yazılımıdır.

---

## ✨ Öne Çıkan Özellikler

### 🎹 Özelleştirilebilir 3D Piyano Klavyesi & Tuş Atama
* **Başlangıç Aralığı:** Varsayılan olarak **3 Oktav (Oktav 3, 4, 5 — `C3`–`B5`)**, yani **21 beyaz tuş + 15 diyez (siyah) tuş** ile açılır.
* **Anlık Aralık Değiştirme:** Üst konsoldan tuş sayısı (`7–52` beyaz tuş veya tam **88 tuş**), başlangıç oktavı (`1–6`), diyez gösterimi ve `C/D ↔ Do/Re` notasyonu tek tıkla değiştirilebilir.
* **Tamamen Özel Klavye Tuş Atama (`⌨ Tuş Ata`):**
  * İstediğin herhangi bir piyano tuşuna (beyaz veya diyez) bilgisayar klavyenden istediğin tuşu ya da `Shift + Tuş` kombinasyonunu atayabilirsin.
  * Ana ekranda herhangi bir tuşa **sağ tıklayarak** hızlı atama yapabilir veya **`Tuş Düzeni...`** yöneticisinden kendi profillerini kaydedebilirsin.
  * **Türkçe Q Klavye** (`Ğ, Ü, Ş, İ, Ö, Ç`) desteği sayesinde tuş kapaklarında gerçek karakterler görünür.
  * **3 Hazır Profil:** *3 Oktav Ergonomik (Z-M / A-J / Q-U + Shift Diyez)*, *Virtual Piano (1-7 / Q-U / A-J + Shift Diyez)* ve *Tek Tuş DAW (Shiftsiz)*.
* **Fare & Glissando:** Tuşlar üzerinde sürükleyerek *glissando* yapabilir, tuşa tıkladığın dikey konuma göre tuş sertliğini (velocity) değiştirebilirsin.

### 🔊 Ultra Düşük Gecikmeli Ses Motoru & Stüdyo DSP
* **WASAPI Pro Audio (`IAudioClient3`):** Windows ses kartının doğal örnekleme hızıyla (`44.1 / 48 kHz`) eşleşerek ~10 ms seviyesinde tepki verir.
* **Kilitsiz (Lock-Free) Wavetable Sentez (72 Polifoni):** Gerçek piyano tel sertliği (*inharmonicity*), 3 telli unizon titreşimi, velocity duyarlı çekiç vuruşu ve stereo ses tahtası konumlandırmasıyla 6 dahili ton:
  * *Concert Grand (Kuyruklu)*, *Felt / Sinematik Piyano*, *Bright Stage Grand*, *Rhodes Elektrik Piyano*, *Warm Studio Upright*, *Celesta / Cam Piyano*.
* **SoundFont (`.sf2`) Desteği:** `MeltySynth` motoruyla herhangi bir `.sf2` ses bankasını sürükle-bırak ile yükleyip içindeki enstrüman/preset'leri seçebilirsin.
* **Gerçek Zamanlı Efekt Zinciri:** Reverb (*Kapalı / Stüdyo Odası / Konser Salonu / Katedral*), 3-Bant EQ, Parlaklık (Brilliance), Transpoze (`±12`), `440 Hz / 432 Hz` akort ve yumuşak analog limiter.

### 🌟 60 FPS Görseller, OLED Monitör & Pratik Araçları
* **2 Stüdyo Teması:** Tek tıkla **Klasik Altın & Lake** ve **Modern Neon** temaları arasında geçiş.
* **Şelale & Parçacık Görselleştirici:** Önbellekli (`SKImage`) 60 FPS yükselen/düşen ışıklı notalar ve velocity duyarlı parçacık efektleri.
* **OLED Stüdyo Ekranı:** Canlı **akor tespiti** (`Cmaj7`, `C#m7`, çevrimler vb.), polifoni göstergesi, gerçek zamanlı **ses dalga formu (oscilloscope)** ve stereo peak-hold **VU metre**.
* **MIDI Pratik & Bekleme Modu (Wait Mode):** Dahili 5 eser (*Ay Işığı Sonatı*, *Für Elise*, *Türk Marşı*, *Canon in D*, *Hicaz Etüdü*) veya sürükle-bırak `.mid` dosyalarıyla sağ/sol el ayrımı, tempo ayarı ve doğru tuşa basana kadar bekleyen pratik modu.
* **Gam & Makam Rehberi:** Majör, Minör, Blues, Pentatonik ve **Hicaz / Nihavend / Kürdi** makamlarını klavye üzerinde görsel olarak işaretler.
* **Metronom & Kayıt:** `2/4`, `3/4`, `4/4`, `6/8`, `7/8`, `9/8` ölçülü metronom; canlı performansı kaydetme, tekrar dinleme ve **`.wav` / `.mid`** olarak dışa aktarma.
* **USB / Bluetooth MIDI Klavye Desteği:** Fiziksel MIDI klavyeler ve Sustain / Soft / Sostenuto pedallarıyla tam uyumlu.

---

## ⌨️ Temel Kısayollar

| Kısayol | İşlev |
| :--- | :--- |
| **`Space`** | Sustain Pedalı (basılı tutulduğu sürece) |
| **`←` / `→`** | Başlangıç oktavını kaydır |
| **Sağ Tık (Tuş Üzerinde)** | Seçili piyano tuşu için hızlı klavye ataması başlat |
| **`ESC`** | Tuş Atama Modundan çık |
| **Sürükle & Bırak** | Pencereye `.sf2` SoundFont veya `.mid` dosyası bırakarak doğrudan yükle |

---

## 🛠️ Kurulum ve Çalıştırma

### Gereksinimler
* **Windows 10 / 11**
* **[.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)** (Desktop Runtime dahil)

### Komut Satırı ile Derleme ve Çalıştırma
```bash
git clone <repo-url>
cd CloudPiano
dotnet build CloudPiano.sln -c Release
dotnet run --project CloudPiano/CloudPiano.csproj -c Release
```

### Visual Studio ile Açma
1. `CloudPiano.sln` çözüm dosyasını Visual Studio 2022 (17.12+) ile açın.
2. NuGet paketleri otomatik geri yüklenecektir.
3. `F5` ile çalıştırın.

---

## 🧩 Kullanılan Teknolojiler ve Mimari

| Paket / Teknoloji | Kullanım Amacı |
| :--- | :--- |
| **C# / .NET 9 (WPF)** | Masaüstü uygulama çatısı ve dinamik tema sistemi |
| **SkiaSharp.Views.WPF** | 60 FPS önbellekli 3D klavye, şelale, parçacık ve OLED çizimleri |
| **NAudio (WASAPI / MIDI)** | `IAudioClient3` düşük gecikmeli ses çıkışı, donanım MIDI, WAV/MIDI dışa aktarım |
| **MeltySynth** | SoundFont2 (`.sf2`) sentez motoru |

```text
CloudPiano/
├── Audio/          # Kilitsiz wavetable sentez, SoundFont, DSP (Reverb/EQ/Limiter), WAV/MIDI kayıt
├── Input/          # Özel tuş atama servisi, Türkçe klavye etiketleyici, donanım MIDI ve MIDI pratik oynatıcı
├── Models/         # Ayar modelleri, akor tespiti, gam/makam müzik teorisi
├── Rendering/      # SkiaSharp 3D piyano klavyesi, şelale/parçacık ve OLED VU/osiloskop
├── Services/       # JSON ayar kalıcılığı
└── Views/          # Özel Tuş Atama Yöneticisi penceresi
```
