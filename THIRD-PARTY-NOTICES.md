# Third-party notices

classification: [ATTN-PUBLIC]

- **Scope:** Which packages of others do the modules use, and under which licences?
- **Keywords:** third party, licences, notices, packages, LibTiff.NET, LibTessDotNet, Silk.NET
- **Status:** current
- **Updated:** 2026-12-29
- **Sources:** `Directory.Packages.props`; the licence files linked below, read on 2026-12-23, those for `Sar.Gpu` on 2026-12-28

Xraypro is under the [MIT licence](LICENSE). Its modules refer to these packages and do not contain them; NuGet fetches them. Whoever passes on a program that contains them must pass on their notices too.

A test compares this table with the packages that the build really resolves. Packages for building and testing only are not listed.

| Package | Version | Licence | Used by |
| --- | --- | --- | --- |
| BitMiracle.LibTiff.NET | 2.4.660 | BSD 3-clause style | `Geo` |
| LibTessDotNet | 1.1.15 | SGI Free Software License B 2.0 (the package states MIT) | `Sar` |
| Microsoft.DotNet.PlatformAbstractions | 3.1.6 | MIT | `Sar.Gpu` |
| Microsoft.Extensions.DependencyModel | 9.0.9 | MIT | `Sar.Gpu` |
| Silk.NET.Core | 2.23.0 | MIT | `Sar.Gpu` |
| Silk.NET.Vulkan | 2.23.0 | MIT | `Sar.Gpu` |
| Silk.NET.Vulkan.Extensions.KHR | 2.23.0 | MIT | `Sar.Gpu` |
| System.IO.Pipelines | 9.0.9 | MIT | `Sar.Gpu`, on .NET 8 only |
| System.Text.Encodings.Web | 9.0.9 | MIT | `Sar.Gpu`, on .NET 8 only |
| System.Text.Json | 9.0.9 | MIT | `Sar.Gpu`, on .NET 8 only |

The licences of LibTessDotNet and Silk.NET were read at the tag of the version. For LibTiff.NET there was no such file at a tag, so it was read on the project's main branch. The package itself states "Copyright (C) 2008-2024, Bit Miracle".

Map and elevation data are not part of this repository. Their licences are described in the [user guide](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/20-geo.md).

## BitMiracle.LibTiff.NET

Source: <https://raw.githubusercontent.com/BitMiracle/libtiff.net/master/license.txt>

```text
LibTiff.Net

Copyright (c) 2008-2026 Bit Miracle
http://www.bitmiracle.com
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:
  Redistributions of source code must retain the above copyright notice,
  this list of conditions and the following disclaimer.

  Redistributions in binary form must reproduce the above copyright
  notice, this list of conditions and the following disclaimer in the
  documentation and/or other materials provided with the distribution.

  Neither the name of the Bit Miracle nor the names of its contributors
  may be used to endorse or promote products derived from this software
  without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS
IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED
TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A
PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL BIT MIRACLE BE
LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR
CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF
SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF
THE POSSIBILITY OF SUCH DAMAGE.


This software is based in part on the
The Independent JPEG Group's JPEG software
http://www.ijg.org/

Copyright (C) 1991-1998, Thomas G. Lane.


This software is based in part on the
LibTIFF - TIFF Library and Utilities
http://www.remotesensing.org/libtiff/

Copyright (c) 1988-1997 Sam Leffler
Copyright (c) 1991-1997 Silicon Graphics, Inc.


Portions Copyright (C) 2006, ComponentAce
http://www.componentace.com
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:
  Redistributions of source code must retain the above copyright notice,
  this list of conditions and the following disclaimer.

  Redistributions in binary form must reproduce the above copyright
  notice, this list of conditions and the following disclaimer in the
  documentation and/or other materials provided with the distribution.

  Neither the name of ComponentAce nor the names of its contributors
  may be used to endorse or promote products derived from this software
  without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS
IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED
TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A
PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED
TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR
PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## LibTessDotNet

Source: <https://raw.githubusercontent.com/speps/LibTessDotNet/v1.1.15/LICENSE.txt>

```text
SGI FREE SOFTWARE LICENSE B (Version 2.0, Sept. 18, 2008)
Copyright (C) 2011 Silicon Graphics, Inc.
All Rights Reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
of the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice including the dates of first publication and either this
permission notice or a reference to http://oss.sgi.com/projects/FreeB/ shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A
PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL SILICON GRAPHICS, INC.
BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE
OR OTHER DEALINGS IN THE SOFTWARE.

Except as contained in this notice, the name of Silicon Graphics, Inc. shall not
be used in advertising or otherwise to promote the sale, use or other dealings in
this Software without prior written authorization from Silicon Graphics, Inc.
```

## Silk.NET.Core

Source: <https://raw.githubusercontent.com/dotnet/Silk.NET/v2.23.0/LICENSE.md>

```text
MIT License

- Copyright (c) 2019-2020 Ultz Limited
- Copyright (c) 2021- .NET Foundation and Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Silk.NET.Vulkan

The licence of [Silk.NET.Core](#silknetcore).

## Silk.NET.Vulkan.Extensions.KHR

The licence of [Silk.NET.Core](#silknetcore).

## Microsoft.Extensions.DependencyModel

Source: `LICENSE.TXT` in the package. The package also has a file `THIRD-PARTY-NOTICES.TXT` with the notices of code by others inside .NET; pass it on as well.

```text
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Microsoft.DotNet.PlatformAbstractions

The licence of [Microsoft.Extensions.DependencyModel](#microsoftextensionsdependencymodel), with a `THIRD-PARTY-NOTICES.TXT` of its own in the package.

## System.IO.Pipelines

The licence of [Microsoft.Extensions.DependencyModel](#microsoftextensionsdependencymodel), with a `THIRD-PARTY-NOTICES.TXT` of its own in the package.

## System.Text.Encodings.Web

The licence of [Microsoft.Extensions.DependencyModel](#microsoftextensionsdependencymodel), with a `THIRD-PARTY-NOTICES.TXT` of its own in the package.

## System.Text.Json

The licence of [Microsoft.Extensions.DependencyModel](#microsoftextensionsdependencymodel), with a `THIRD-PARTY-NOTICES.TXT` of its own in the package.
