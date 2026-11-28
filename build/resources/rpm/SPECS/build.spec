Name:           LiberCode
Version:        %{_version}
Release:        1
Summary:        Native cross-platform AI coding and agent orchestration workbench
License:        MIT
AutoReqProv:    no

%description
Native cross-platform AI coding and agent orchestration workbench built with .NET 10, Avalonia 12, and NativeAOT.

%install
mkdir -p %{buildroot}/opt/LiberCode
mkdir -p %{buildroot}/usr/bin
mkdir -p %{buildroot}/usr/share/applications
mkdir -p %{buildroot}/usr/share/icons
cp -a %{_topdir}/../..//LiberCode/. %{buildroot}/opt/LiberCode/
ln -sf /opt/LiberCode/LiberCode %{buildroot}/usr/bin/LiberCode
cp %{_topdir}/../../resources/_common/applications/LiberCode.desktop %{buildroot}/usr/share/applications/
cp %{_topdir}/../../resources/_common/icons/LiberCode.png %{buildroot}/usr/share/icons/

%files
/opt/LiberCode
/usr/bin/LiberCode
/usr/share/applications/LiberCode.desktop
/usr/share/icons/LiberCode.png
