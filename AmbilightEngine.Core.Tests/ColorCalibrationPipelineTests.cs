using AmbilightEngine.Core.Processing;

namespace AmbilightEngine.Core.Tests;

public sealed class ColorCalibrationPipelineTests
{
    private static byte[] MakeSolidBgraFrame(int w, int h, byte r, byte g, byte b)
    {
        byte[] buf = new byte[w * h * 4];
        for (int i = 0; i < buf.Length; i += 4)
        {
            buf[i] = b;
            buf[i + 1] = g;
            buf[i + 2] = r;
            buf[i + 3] = 255;
        }
        return buf;
    }

    private static RgbColor RunSettled(ImageProcessor proc, byte[] frame, int w, int h)
    {
        RgbColor last = default;
        for (int i = 0; i < 12; i++)
        {
            last = proc.ProcessFrame(frame, w * 4, w, h)[0];
        }
        return last;
    }

    [Fact]
    public void SixAxisCalibration_NeverAltersWhiteOrAnyGrayLevel()
    {
        var zones = new[] { new CaptureZone(0, 0, 8, 8) };
        var proc = new ImageProcessor(zones);
        proc.SetDynamics(1.0f, 1.0f, 1.0f, 0);
        proc.ApplyColorCalibration(100, 1.0, 0, 6500, 2.2);
        proc.SetChannelCalibration(0.95f, 1.0f, 0f, 0.88f, 1.0f, 0f, 0.80f, 1.0f, 0f);

        byte[] whiteFrame = MakeSolidBgraFrame(8, 8, 255, 255, 255);
        byte[] gray50Frame = MakeSolidBgraFrame(8, 8, 128, 128, 128);
        byte[] gray20Frame = MakeSolidBgraFrame(8, 8, 51, 51, 51);

        RgbColor whiteBefore = RunSettled(proc, whiteFrame, 8, 8);
        RgbColor gray50Before = RunSettled(proc, gray50Frame, 8, 8);
        RgbColor gray20Before = RunSettled(proc, gray20Frame, 8, 8);

        // Ekstremalne przesunięcia wszystkich 6 kolorów
        proc.SetSixAxisCalibration(
            redHueDeg: 35f, redSatScale: 1.4f,
            yellowHueDeg: -30f, yellowSatScale: 1.3f,
            greenHueDeg: 40f, greenSatScale: 0.7f,
            cyanHueDeg: -25f, cyanSatScale: 1.4f,
            blueHueDeg: 30f, blueSatScale: 1.2f,
            magentaHueDeg: -35f, magentaSatScale: 0.8f);

        RgbColor whiteAfter = RunSettled(proc, whiteFrame, 8, 8);
        RgbColor gray50After = RunSettled(proc, gray50Frame, 8, 8);
        RgbColor gray20After = RunSettled(proc, gray20Frame, 8, 8);

        Assert.Equal(whiteBefore, whiteAfter);
        Assert.Equal(gray50Before, gray50After);
        Assert.Equal(gray20Before, gray20After);
    }

    [Fact]
    public void GrayMidtoneBalance_AdjustsGray50_WithoutMovingWhite100()
    {
        var zones = new[] { new CaptureZone(0, 0, 8, 8) };
        var proc = new ImageProcessor(zones);
        proc.SetDynamics(1.0f, 1.0f, 1.0f, 0);
        proc.ApplyColorCalibration(100, 1.0, 0, 6500, 2.0);
        proc.SetChannelCalibration(0.90f, 1.0f, 0f, 0.85f, 1.0f, 0f, 0.75f, 1.0f, 0f);

        byte[] whiteFrame = MakeSolidBgraFrame(8, 8, 255, 255, 255);
        byte[] grayFrame = MakeSolidBgraFrame(8, 8, 128, 128, 128);

        RgbColor whiteBefore = RunSettled(proc, whiteFrame, 8, 8);
        RgbColor grayBefore = RunSettled(proc, grayFrame, 8, 8);

        // Zmieniamy mocno Szarość 50% (gamma kanałów R i B), zostawiając Biel 100% (Gain) bez zmian
        proc.SetChannelCalibration(0.90f, 0.65f, 0f, 0.85f, 1.0f, 0f, 0.75f, 1.55f, 0f);

        RgbColor whiteAfter = RunSettled(proc, whiteFrame, 8, 8);
        RgbColor grayAfter = RunSettled(proc, grayFrame, 8, 8);

        // Biel 100% musi pozostać identyczna co do 1 bitu!
        Assert.Equal(whiteBefore, whiteAfter);
        // Natomiast Szarość 50% zmieniła balans (mniej R, więcej B)
        Assert.True(grayAfter.R < grayBefore.R);
        Assert.True(grayAfter.B > grayBefore.B);
    }

    [Fact]
    public void HighProfileSaturation_NeverYellowsCalibratedGray()
    {
        var zones = new[] { new CaptureZone(0, 0, 8, 8) };
        var proc = new ImageProcessor(zones);
        proc.SetDynamics(1.0f, 1.0f, 1.0f, 0);
        // Kalibracja sprzętowa taśmy (np. zbicie niebieskiego do 65%, bo taśma jest zimna)
        proc.SetChannelCalibration(1.0f, 1.0f, 0f, 0.85f, 1.0f, 0f, 0.65f, 1.0f, 0f);

        byte[] grayFrame = MakeSolidBgraFrame(8, 8, 128, 128, 128);

        proc.ApplyColorCalibration(100, saturation: 1.0, blackCutoff: 0, kelvin: 6500, gamma: 2.2);
        RgbColor graySat1 = RunSettled(proc, grayFrame, 8, 8);

        // Nawet ekstremalne nasycenie profilu (2.5x) nie może zmienić neutralnej szarości (128,128,128)!
        proc.ApplyColorCalibration(100, saturation: 2.5, blackCutoff: 0, kelvin: 6500, gamma: 2.2);
        RgbColor graySat25 = RunSettled(proc, grayFrame, 8, 8);

        Assert.Equal(graySat1, graySat25);
    }

    [Fact]
    public void SixAxisYellowHueShift_ShiftsYellowTowardWarmWithoutTouchingPureRedOrPureGreen()
    {
        var zones = new[] { new CaptureZone(0, 0, 8, 8) };
        var proc = new ImageProcessor(zones);
        proc.SetDynamics(1.0f, 1.0f, 1.0f, 0);
        proc.ApplyColorCalibration(100, 1.0, 0, 6500, 1.0);

        byte[] redFrame = MakeSolidBgraFrame(8, 8, 255, 0, 0);
        byte[] greenFrame = MakeSolidBgraFrame(8, 8, 0, 255, 0);
        byte[] yellowFrame = MakeSolidBgraFrame(8, 8, 255, 255, 0);

        RgbColor redBefore = RunSettled(proc, redFrame, 8, 8);
        RgbColor greenBefore = RunSettled(proc, greenFrame, 8, 8);
        RgbColor yellowBefore = RunSettled(proc, yellowFrame, 8, 8);

        // Przesuwamy TYLKO żółty o -25 stopni (w stronę złota/pomarańczy, redukując zielonkawy odcień)
        proc.SetSixAxisCalibration(
            0f, 1f,
            -25f, 1f,
            0f, 1f,
            0f, 1f,
            0f, 1f,
            0f, 1f);

        RgbColor redAfter = RunSettled(proc, redFrame, 8, 8);
        RgbColor greenAfter = RunSettled(proc, greenFrame, 8, 8);
        RgbColor yellowAfter = RunSettled(proc, yellowFrame, 8, 8);

        Assert.Equal(redBefore, redAfter);
        Assert.Equal(greenBefore, greenAfter);
        Assert.Equal(255, yellowAfter.R);
        Assert.True(yellowAfter.G < yellowBefore.G, $"Żółty powinien mieć mniej zielonego (przed={yellowBefore.G}, po={yellowAfter.G})");
    }

    [Fact]
    public void CalibrationSceneBypass_IgnoresWarmProfileTemperatureDuringCalibration()
    {
        var zones = new[] { new CaptureZone(0, 0, 8, 8) };
        var proc = new ImageProcessor(zones);
        proc.SetDynamics(1.0f, 1.0f, 1.0f, 0);
        // Profil użytkownika ustawiony na ciepłe 4200K i mocne nasycenie 2.2
        proc.ApplyColorCalibration(100, saturation: 2.2, blackCutoff: 0, kelvin: 4200, gamma: 1.0);

        byte[] grayFrame = MakeSolidBgraFrame(8, 8, 150, 150, 150);

        proc.SetCalibrationSceneBypass(true);
        RgbColor duringCalibration = RunSettled(proc, grayFrame, 8, 8);
        // W trybie kalibracji szarość musi być idealnie równa R == G == B == 150
        Assert.Equal(150, duringCalibration.R);
        Assert.Equal(150, duringCalibration.G);
        Assert.Equal(150, duringCalibration.B);

        proc.SetCalibrationSceneBypass(false);
        RgbColor afterCalibration = RunSettled(proc, grayFrame, 8, 8);
        // Po wyjściu z kalibracji wraca ciepły profil 4200K (R > B)
        Assert.True(afterCalibration.R > afterCalibration.B);
    }
}
