using SilksongCoop.Plugin;

namespace SilksongCoop.Tests;

/// <summary>La comprobación de versión: el mod solo se activa con un Assembly-CSharp.dll comprobado.</summary>
public static partial class Program {
    private static void RunGameBuildTests() {
        Run("Versión del juego: la huella comprobada se reconoce, en mayúsculas o minúsculas", KnownBuildMatches);
        Run("Versión del juego: una huella desconocida o ilegible apaga el mod", UnknownBuildDoesNotMatch);
    }

    private static void KnownBuildMatches() {
        const string hash = "70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB";
        Assert(GameBuild.Match(hash) == "1.0.30000", "no reconoce la 1.0.30000");
        Assert(GameBuild.Match(hash.ToLowerInvariant()) == "1.0.30000", "falla con minúsculas");
        // Sea of Sorrow
        const string seaOfSorrow = "A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937";
        Assert(GameBuild.Match(seaOfSorrow) == "1.1.33339", "no reconoce la 1.1.33339");
    }

    private static void UnknownBuildDoesNotMatch() {
        Assert(GameBuild.Match(new string('0', 64)) == null, "aceptó una huella desconocida");
        Assert(GameBuild.Match(null) == null, "aceptó un archivo que no se pudo leer");
        Assert(GameBuild.HashFile("no-existe.dll") == null, "dio huella de un archivo que no existe");
    }
}
