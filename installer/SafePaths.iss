const
  InvalidHandle = $FFFFFFFF;
  FileReadAttributes = $80;
  DeleteAccess = $10000;
  DirectoryAttribute = $10;
  ReparseAttribute = $400;

type
  TAttributeTagInfo = record
    Attributes: Cardinal;
    ReparseTag: Cardinal;
  end;

function OpenNativeFile(Name: String; Access, Share, Security, Disposition, Flags, Template: Cardinal): Cardinal;
  external 'CreateFileW@kernel32.dll stdcall';
function CloseNativeHandle(Handle: Cardinal): Integer;
  external 'CloseHandle@kernel32.dll stdcall';
function ReadPathAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function NativeAttributes(Handle: Cardinal; InfoClass: Integer; var Info: TAttributeTagInfo; Size: Cardinal): Integer;
  external 'GetFileInformationByHandleEx@kernel32.dll stdcall';
function NativeFinalPath(Handle: Cardinal; Buffer: String; Length, Flags: Cardinal): Cardinal;
  external 'GetFinalPathNameByHandleW@kernel32.dll stdcall';
function MarkNativeFileDeleted(Handle: Cardinal; InfoClass: Integer; var DeleteFile: Byte; Size: Cardinal): Integer;
  external 'SetFileInformationByHandle@kernel32.dll stdcall';

function IsDrivePath(Path: String): Boolean;
begin
  Result := (Length(Path) >= 3) and (Copy(Path, 2, 2) = ':\') and (Pos(':', Copy(Path, 3, Length(Path))) = 0);
end;

function IsSameOrBelow(Path, Boundary: String): Boolean;
begin
  Result := (CompareText(Path, Boundary) = 0) or
    (CompareText(Copy(Path, 1, Length(AddBackslash(Boundary))), AddBackslash(Boundary)) = 0);
end;

function OpenRegularObject(Path: String; IsDirectory, CanDelete: Boolean): Cardinal;
var
  Info: TAttributeTagInfo;
  Access, Sharing, Handle, ActualLength: Cardinal;
  ActualPath: String;
begin
  Result := InvalidHandle;
  Access := FileReadAttributes;
  Sharing := 3;
  if CanDelete then begin
    Access := Access or DeleteAccess;
    Sharing := 1;
  end;
  Handle := OpenNativeFile(Path, Access, Sharing, 0, 3, $02200000, 0);
  if Handle = InvalidHandle then exit;
  try
    if NativeAttributes(Handle, 9, Info, 8) = 0 then exit;
    if (Info.Attributes and ReparseAttribute) <> 0 then exit;
    if ((Info.Attributes and DirectoryAttribute) <> 0) <> IsDirectory then exit;
    if CanDelete and not IsDirectory and ((Info.Attributes and 1) <> 0) then exit;
    if not CanDelete then begin
      SetLength(ActualPath, 4096);
      ActualLength := NativeFinalPath(Handle, ActualPath, Length(ActualPath), 0);
      if (ActualLength = 0) or (ActualLength >= Length(ActualPath)) then exit;
      if CompareText(Copy(ActualPath, 1, ActualLength), '\\?\' + Path) <> 0 then exit;
    end;
    Result := Handle;
  finally
    if Result = InvalidHandle then CloseNativeHandle(Handle);
  end;
end;

function IsRegularDirectory(Path: String): Boolean;
var
  Handle: Cardinal;
begin
  Handle := OpenRegularObject(Path, True, False);
  Result := Handle <> InvalidHandle;
  if Result then CloseNativeHandle(Handle);
end;

function FolderIsEmpty(Path: String): Boolean;
var
  Entry: TFindRec;
begin
  Result := True;
  if not FindFirst(AddBackslash(Path) + '*', Entry) then exit;
  try
    repeat
      if (Entry.Name <> '.') and (Entry.Name <> '..') then begin
        Result := False;
        exit;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;

function IsManagedFolder(Name: String): Boolean;
begin
  Result := (CompareText(Name, 'Data') = 0) or (CompareText(Name, 'Backups') = 0) or
    (CompareText(Name, 'Cache') = 0) or (CompareText(Name, 'Settings') = 0) or (CompareText(Name, 'Logs') = 0);
end;

function VisitManagedObject(Path: String; IsDirectory, TopLevel, Apply: Boolean): Boolean;
var
  Handle: Cardinal;
  Entry: TFindRec;
  ChildIsDirectory, More: Boolean;
  Mark: Byte;
begin
  Result := False;
  Handle := OpenRegularObject(Path, IsDirectory, True);
  if Handle = InvalidHandle then exit;
  try
    if IsDirectory then begin
      if not FindFirst(AddBackslash(Path) + '*', Entry) then exit;
      try
        repeat
          if (Entry.Name <> '.') and (Entry.Name <> '..') then begin
            if (Entry.Attributes and ReparseAttribute) <> 0 then exit;
            ChildIsDirectory := (Entry.Attributes and DirectoryAttribute) <> 0;
            if TopLevel and (not ChildIsDirectory or not IsManagedFolder(Entry.Name)) then exit;
            if not VisitManagedObject(AddBackslash(Path) + Entry.Name, ChildIsDirectory, False, Apply) then exit;
          end;
          More := FindNext(Entry);
        until not More;
      finally
        FindClose(Entry);
      end;
    end;
    if Apply then begin
      Mark := 1;
      if MarkNativeFileDeleted(Handle, 4, Mark, 1) = 0 then exit;
    end;
    Result := True;
  finally
    CloseNativeHandle(Handle);
  end;
end;

function RemoveManagedData(Parent: String): Boolean;
var
  ParentHandle, Attributes: Cardinal;
  Root: String;
begin
  Result := False;
  Parent := RemoveBackslashUnlessRoot(ExpandFileName(Parent));
  if not IsDrivePath(Parent) then exit;
  ParentHandle := OpenRegularObject(Parent, True, False);
  if ParentHandle = InvalidHandle then exit;
  try
    Root := AddBackslash(Parent) + 'CryptoInvestmentManagement';
    Attributes := ReadPathAttributes(Root);
    if Attributes = InvalidHandle then begin
      Result := DLLGetLastError = 2;
      exit;
    end;
    if not VisitManagedObject(Root, True, True, False) then exit;
    Result := VisitManagedObject(Root, True, True, True) and (ReadPathAttributes(Root) = InvalidHandle);
  finally
    CloseNativeHandle(ParentHandle);
  end;
end;
