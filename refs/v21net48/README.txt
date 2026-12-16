V21 Openness reference assemblies
=================================

To build the V21 variant (msbuild -p:TiaApi=V21), copy the CONTENTS of

    <TIA V21 install>\PublicAPI\V21\net48

(the Siemens.Engineering.Base/Step7/WinCC/WinCCUnified/... DLLs) into THIS
folder. They are only compile-time references; the build does not need a
V21 runtime, so this works on a V20 machine.

These are Siemens binaries and are git-ignored on purpose - do not commit
them. The V20 build does not need them.
