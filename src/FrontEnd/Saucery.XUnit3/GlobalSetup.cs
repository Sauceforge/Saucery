using System.Runtime.CompilerServices;

namespace Saucery.XUnit3;

public static class GlobalSetup
{
    [ModuleInitializer]
    public static void Setup() {
        // xUnit v3 currently needs no module-level initialization. Keep this hook for compatibility.
    }
}

/*
* Copyright Andrew Gray, SauceForge
* Date: 31st May 2025
* 
*/
