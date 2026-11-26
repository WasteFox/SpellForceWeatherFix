#!/bin/sh
# Bau mit Mono-mcs gegen die .NET-Framework-4.8-Referenzassemblys (nicht gegen Monos eigene Bibliotheken!)
A=/usr/lib/mono/4.8-api
mcs -nostdlib -target:winexe -win32res:app.res \
  -r:$A/mscorlib.dll -r:$A/System.dll -r:$A/System.Core.dll -r:$A/System.Windows.Forms.dll -r:$A/System.Drawing.dll \
  -out:SpellForceWeatherFix.exe Patcher.cs Wizard.cs AssemblyInfo.cs
