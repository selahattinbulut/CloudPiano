# 🎹 Cloud Piano Studio

![.NET 9](https://img.shields.io/badge/.NET-9.0%20Windows-512BD4?style=flat-square&logo=dotnet)
![C#](https://img.shields.io/badge/Language-C%23-239120?style=flat-square&logo=csharp)
![WPF](https://img.shields.io/badge/UI-WPF%20%2B%20SkiaSharp-0078D4?style=flat-square)
![Audio](https://img.shields.io/badge/Audio-NAudio%20WASAPI%20Pro%20Audio-EBB95E?style=flat-square)

**Cloud Piano Studio**, Windows için C# (.NET 9), WPF, SkiaSharp ve NAudio ile geliştirilmiş; ultra düşük gecikmeli, 60 FPS donanım görünümlü, tamamen özelleştirilebilir profesyonel masaüstü konser piyanosu yazılımıdır.

---

## ✨ Öne Çıkan Özellikler

* **Gam & Makam Rehberi:** Majör, Minör, Blues, Pentatonik ve **Hicaz / Nihavend / Kürdi** makamlarını klavye üzerinde görsel olarak işaretler.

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
