// CsWin32 places each generated type in the namespace Windows metadata assigns it, and those
// assignments have moved between metadata releases (PROPERTYKEY, for example). Declaring the
// candidate namespaces here (empty) lets AudioCollector.cs import all of them without a
// "namespace does not exist" error, whichever release CsWin32 resolves to.
namespace Windows.Win32.Foundation { }
namespace Windows.Win32.System.Com { }
namespace Windows.Win32.System.Com.StructuredStorage { }
namespace Windows.Win32.System.Variant { }
namespace Windows.Win32.UI.Shell.PropertiesSystem { }
namespace Windows.Win32.Devices.Properties { }
namespace Windows.Win32.Media.Audio { }
namespace Windows.Win32.Media.Audio.Endpoints { }
