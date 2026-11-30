# Vivobook Fan

Windows 11 ARM64 utility for monitoring and controlling the two fans in the ASUS Vivobook S 15 (S5507QAD, 15.6-inch, Snapdragon X Elite). This is an independent project.

## Download

1. Install the [Microsoft .NET 9 Desktop Runtime for Windows ARM64](https://dotnet.microsoft.com/en-us/download/dotnet/9.0).
2. Download `VivobookFan-ARM64.exe` from the [latest GitHub release](https://github.com/speakablenglish/vivobook-fan/releases/latest) and run it. The executable is unsigned.

## Screenshots

The screenshots show the Polish interface with sample readings.

![Main dashboard showing the laptop illustration, fan speeds, temperature readings, and cooling controls](docs/images/dashboard.png)

![Compact layout with separate controls for the left and right fans](docs/images/manual-controls.png)

## Compatibility and controls

- Independent fan control requires model **S5507QAD** and BIOS **S5507QAD.368**. Check the model and BIOS version in Windows System Information (`msinfo32`).
- The panel shows left and right fan speeds and temperatures for the CPU, GPU, and NPU/CDSP zones when firmware reports them. The RAM field shows a dash when a reading is unavailable.
- In the manual panel, set the left fan to 20–100% and the right fan to 25–100%, then select **Apply**. If the app asks to connect as administrator, Windows shows a UAC prompt.
- Settings stay active while the app runs, including when minimized to the system tray. Select **Automatic** to restore firmware control. The app also attempts to restore it when exiting or if its monitoring detects a fault, a stopped fan after spin-up, or a thermal-zone reading of at least 85 °C.
- The tray menu includes presets, the live fan speeds, and an animation toggle. The interface is available in Polish, English, Spanish, Simplified Chinese, Hindi, Arabic, French, and Brazilian Portuguese.

## Build

Install the [Microsoft .NET 9 SDK for Windows ARM64](https://dotnet.microsoft.com/en-us/download/dotnet/9.0), then run from the repository root in PowerShell.

```powershell
.\Build.ps1 -OutputName 'VivobookFan-ARM64.exe'
```

## Po polsku

Panel do odczytu obrotów i niezależnego sterowania lewym i prawym wentylatorem w ASUS Vivobook S 15. Tryb ręczny wymaga modelu **S5507QAD** i BIOS-u **S5507QAD.368**. Zainstaluj środowisko .NET Desktop Runtime 9 w wersji ARM64, pobierz plik EXE i uruchom go. Przycisk **Automatyka** przywraca sterowanie przez firmware. [Pobierz najnowszą wersję](https://github.com/speakablenglish/vivobook-fan/releases/latest).
