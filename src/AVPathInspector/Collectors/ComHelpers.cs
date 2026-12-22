using System.Runtime.InteropServices;
using Windows.Win32.Foundation;

namespace Windows.Win32;

/// <summary>
/// Completes CsWin32's generated <c>ComHelpers</c> so its COM structs can be implemented in C#: the IUnknown part
/// of each v-table comes from <see cref="ComWrappers"/>. Used by the camera activity callback.
/// </summary>
internal static unsafe partial class ComHelpers
{
    static partial void PopulateIUnknownImpl<TComInterface>(System.Com.IUnknown.Vtbl* vtable) where TComInterface : unmanaged
    {
        ComWrappers.GetIUnknownImpl(out nint qi, out nint addRef, out nint release);
        vtable->QueryInterface_1 = (delegate* unmanaged[Stdcall]<System.Com.IUnknown*, Guid*, void**, HRESULT>)qi;
        vtable->AddRef_2 = (delegate* unmanaged[Stdcall]<System.Com.IUnknown*, uint>)addRef;
        vtable->Release_3 = (delegate* unmanaged[Stdcall]<System.Com.IUnknown*, uint>)release;
    }
}
