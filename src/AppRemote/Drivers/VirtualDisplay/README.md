# Virtual Display Driver

Third-party driver packages from [VirtualDrivers/Virtual-Display-Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver), distributed under the accompanying MIT licenses. The archives are unmodified upstream release assets.

| Windows | Package | SHA-256 |
| --- | --- | --- |
| Windows 10 (2004 or later), x64 | [24.12.24](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/tag/24.12.24) | `F93E7CE3D640C83C419B1B72D2C83B2D8E34D83E8B7BA11F3328A40D2DA82FA4` |
| Windows 11, x64 | [26.12.3](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/tag/26.12.3) | `9238068C6288E05445381E7BFB111D71E1A554D44F5F9293D5156D181C83C066` |

The older package is selected on Windows 10 because the newer driver did not create an active virtual display on the Windows 10 test system. The 24.12.24 checksum is locally computed; the 26.12.3 checksum was checked against the upstream release digest.

AppRemote checks bundled archive hashes before installation. Custom ZIP packages must contain the compatible x64 VDD driver files and are staged through Windows driver management for package validation. User-selected EXE installers run separately after confirmation. Driver modifications require administrator approval; AppRemote does not change driver signature enforcement or Secure Boot settings. Existing detected drivers are not automatically replaced.

The driver configuration and required files are placed in the system drive's VirtualDisplayDriver directory. Existing vdd_settings.xml is preserved.
