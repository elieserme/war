{ The session of the operator (docs/12 §1, §5.1): the sign in (with the two-step code), the company
  and the store, kept in the local database of the company (the refresh token sealed by the DPAPI),
  and the resume when the app opens: online when the API answers, offline with what was kept when
  there is no network. The screens call it; it has no form of its own, so the tests drive it. }
unit uSession;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpjson, uConfig, uDb, uApi;

type
  TSignInResult = (srSignedIn, srMfaRequired);
  TResumeResult = (rrNone, rrOnline, rrOffline);

  TStoreInfo = record
    Id, Name: string;
  end;
  TStoreList = array of TStoreInfo;

  TSession = class
  private
    FConfig: TAppConfig;
    FTokens: TTokens;
    FApi: TApiClient;
    FDb: TLocalDb;
    FAuth: TJSONObject;
    FStores: TStoreList;
    FOnline: Boolean;
    FChallenge: string;
    procedure TokensChanged(Sender: TObject);
    procedure PersistRefresh;
    procedure OpenCompany(const CompanyId: string);
    procedure Accept(Auth: TJSONObject);
    function Str(const Path: string): string;
    procedure LoadCachedStores;
  public
    constructor Create(AConfig: TAppConfig);
    destructor Destroy; override;
    { Email and password; srMfaRequired asks for VerifyMfa next. }
    function SignIn(const Email, Password: string): TSignInResult;
    procedure VerifyMfa(const Code: string);
    { The companies of the user: tenantId=tradeName, one per line. }
    function Companies: TStringList;
    procedure SwitchCompany(const TenantId: string);
    { The stores the user may sell in (asked to the API and kept). }
    function LoadStores: TStoreList;
    procedure SelectStore(const StoreId: string);
    { At start: the last session, online if the API takes it, offline if there is no network. }
    function Resume: TResumeResult;
    procedure SignOut;
    function Can(const Permission: string): Boolean;
    function SignedIn: Boolean;
    property Online: Boolean read FOnline;
    property Api: TApiClient read FApi;
    property Db: TLocalDb read FDb;
    property Config: TAppConfig read FConfig;
    property Stores: TStoreList read FStores;
    function UserName: string;
    function UserId: string;
    function CompanyId: string;
    { The CNPJ (or CPF) of the company, formatted. }
    function CompanyDocument: string;
    function CompanyName: string;
    function StoreId: string;
    function StoreName: string;
  end;

implementation

uses
  uDpapi;

constructor TSession.Create(AConfig: TAppConfig);
begin
  FConfig := AConfig;
  FTokens := TTokens.Create;
  FTokens.OnChange := @TokensChanged;
  FApi := TApiClient.Create(FConfig.ApiUrl, FTokens);
end;

destructor TSession.Destroy;
begin
  FApi.Free;
  FTokens.Free;
  FDb.Free;
  FAuth.Free;
  inherited Destroy;
end;

procedure TSession.TokensChanged(Sender: TObject);
begin
  // The refresh rotates at each use: keep the new one (the database is of the main thread)
  if GetCurrentThreadId = MainThreadID then
    PersistRefresh
  else
    TThread.Queue(nil, @PersistRefresh);
end;

procedure TSession.PersistRefresh;
begin
  if FDb = nil then
    Exit;
  if FTokens.Refresh = '' then
    FDb.DeleteMeta('refresh_token')
  else
    FDb.SetMeta('refresh_token', Seal(FTokens.Refresh));
end;

procedure TSession.OpenCompany(const CompanyId: string);
begin
  if (FDb <> nil) and (FDb.Meta('company_id') = CompanyId) then
    Exit;
  FreeAndNil(FDb);
  FDb := TLocalDb.Create(FConfig.DatabaseFile(CompanyId));
  FDb.SetMeta('company_id', CompanyId);
end;

procedure TSession.Accept(Auth: TJSONObject);
var
  Kept: TJSONObject;
begin
  FreeAndNil(FAuth);
  FAuth := Auth;
  OpenCompany(Str('company.id'));
  FTokens.SetTokens(FAuth.Get('accessToken', ''), FAuth.Get('refreshToken', ''));
  // What the screens show offline: the auth without the tokens
  Kept := TJSONObject(FAuth.Clone);
  try
    Kept.Delete('accessToken');
    Kept.Delete('refreshToken');
    FDb.SetMeta('auth', Kept.AsJSON);
  finally
    Kept.Free;
  end;
  FConfig.LastCompany := CompanyId;
  FOnline := True;
end;

function TSession.Str(const Path: string): string;
var
  Data: TJSONData;
begin
  Result := '';
  if FAuth = nil then
    Exit;
  Data := FAuth.FindPath(Path);
  if (Data <> nil) and not Data.IsNull then
    Result := Data.AsString;
end;

function TSession.SignIn(const Email, Password: string): TSignInResult;
var
  Body: TJSONObject;
  Answer: TJSONData;
begin
  Body := TJSONObject.Create(['email', Trim(Email), 'password', Password]);
  try
    Answer := FApi.Post('/auth/signin', Body, False);
  finally
    Body.Free;
  end;
  if TJSONObject(Answer).Get('mfaRequired', False) then
  begin
    FChallenge := TJSONObject(Answer).Get('challenge', '');
    Answer.Free;
    Exit(srMfaRequired);
  end;
  Accept(TJSONObject(Answer));
  Result := srSignedIn;
end;

procedure TSession.VerifyMfa(const Code: string);
var
  Body: TJSONObject;
begin
  Body := TJSONObject.Create(['challenge', FChallenge, 'code', Trim(Code)]);
  try
    Accept(TJSONObject(FApi.Post('/auth/mfa/verify', Body, False)));
    FChallenge := '';
  finally
    Body.Free;
  end;
end;

function TSession.Companies: TStringList;
var
  List: TJSONArray;
  I: Integer;
begin
  Result := TStringList.Create;
  if (FAuth = nil) or not FAuth.Find('companies', List) then
    Exit;
  for I := 0 to List.Count - 1 do
    Result.Add(List.Objects[I].Get('tenantId', '') + '=' + List.Objects[I].Get('tradeName', ''));
end;

procedure TSession.SwitchCompany(const TenantId: string);
var
  Body: TJSONObject;
begin
  if TenantId = CompanyId then
    Exit;
  Body := TJSONObject.Create(['tenantId', TenantId]);
  try
    Accept(TJSONObject(FApi.Post('/auth/switch-tenant', Body)));
  finally
    Body.Free;
  end;
end;

function TSession.LoadStores: TStoreList;
var
  Me, List: TJSONData;
  Allowed: TJSONArray;
  Kept: TJSONArray;
  I, J: Integer;
  Ok: Boolean;
begin
  Me := FApi.Get('/auth/me');
  List := nil;
  try
    List := FApi.Get('/stores?page=0&size=100&sort=name');
    Allowed := TJSONObject(Me).Get('stores', TJSONArray(nil));
    Kept := TJSONArray.Create;
    try
      for I := 0 to TJSONArray(List).Count - 1 do
      begin
        // The stores of the bond (none = all of them)
        Ok := (Allowed = nil) or (Allowed.Count = 0);
        if not Ok then
          for J := 0 to Allowed.Count - 1 do
            if Allowed.Strings[J] = TJSONArray(List).Objects[I].Get('id', '') then
              Ok := True;
        if Ok and TJSONArray(List).Objects[I].Get('active', True) then
          Kept.Add(TJSONObject.Create(['id', TJSONArray(List).Objects[I].Get('id', ''),
            'name', TJSONArray(List).Objects[I].Get('name', '')]));
      end;
      FDb.SetMeta('stores', Kept.AsJSON);
    finally
      Kept.Free;
    end;
  finally
    Me.Free;
    List.Free;
  end;
  LoadCachedStores;
  Result := FStores;
end;

procedure TSession.LoadCachedStores;
var
  Data: TJSONData;
  I: Integer;
begin
  SetLength(FStores, 0);
  Data := GetJSON(FDb.Meta('stores', '[]'));
  try
    SetLength(FStores, TJSONArray(Data).Count);
    for I := 0 to TJSONArray(Data).Count - 1 do
    begin
      FStores[I].Id := TJSONArray(Data).Objects[I].Get('id', '');
      FStores[I].Name := TJSONArray(Data).Objects[I].Get('name', '');
    end;
  finally
    Data.Free;
  end;
end;

procedure TSession.SelectStore(const StoreId: string);
var
  Store: TStoreInfo;
begin
  for Store in FStores do
    if Store.Id = StoreId then
    begin
      FDb.SetMeta('store_id', StoreId);
      Exit;
    end;
  raise Exception.Create('Essa loja não é sua.');
end;

function TSession.Resume: TResumeResult;
var
  Company, Sealed: string;
  Me: TJSONData;
  Refresh: string;
begin
  Result := rrNone;
  Company := FConfig.LastCompany;
  if Company = '' then
    Exit;
  OpenCompany(Company);
  Sealed := FDb.Meta('refresh_token');
  if (Sealed = '') or (FDb.Meta('auth') = '') then
    Exit;
  try
    Refresh := Unseal(Sealed);
  except
    // Sealed by another Windows user: sign in again
    Exit;
  end;
  FreeAndNil(FAuth);
  FAuth := TJSONObject(GetJSON(FDb.Meta('auth')));
  LoadCachedStores;
  FTokens.SetTokens('', Refresh);
  try
    Me := FApi.Get('/auth/me');
    try
      // The permissions and the name may have changed since the last session
      FAuth.Delete('permissions');
      FAuth.Add('permissions', TJSONObject(Me).Get('permissions', TJSONArray(nil)).Clone);
      FAuth.Delete('user');
      FAuth.Add('user', TJSONObject(Me).Get('user', TJSONObject(nil)).Clone);
      FDb.SetMeta('auth', FAuth.AsJSON);
    finally
      Me.Free;
    end;
    FOnline := True;
    Result := rrOnline;
  except
    on ENetworkError do
    begin
      FOnline := False;
      Result := rrOffline;
    end;
    on EApiError do
    begin
      // The refresh was refused (signed out elsewhere, password changed)
      FreeAndNil(FAuth);
      Result := rrNone;
    end;
  end;
end;

procedure TSession.SignOut;
var
  Body: TJSONObject;
begin
  if FTokens.Refresh <> '' then
  begin
    Body := TJSONObject.Create(['refreshToken', FTokens.Refresh]);
    try
      try
        FApi.Post('/auth/signout', Body).Free;
      except
        // Offline or already over: the local session ends anyway
      end;
    finally
      Body.Free;
    end;
  end;
  FTokens.Clear;
  FreeAndNil(FAuth);
end;

function TSession.Can(const Permission: string): Boolean;
var
  List: TJSONArray;
  I: Integer;
begin
  Result := False;
  if (FAuth = nil) or not FAuth.Find('permissions', List) then
    Exit;
  for I := 0 to List.Count - 1 do
    if (List.Strings[I] = '*') or (List.Strings[I] = Permission) then
      Exit(True);
end;

function TSession.SignedIn: Boolean;
begin
  Result := FAuth <> nil;
end;

function TSession.UserName: string;
begin
  Result := Str('user.name');
end;

function TSession.UserId: string;
begin
  Result := Str('user.id');
end;

function TSession.CompanyDocument: string;
var
  D: string;
begin
  D := Str('company.cnpj');
  if Length(D) = 14 then
    Result := Format('CNPJ %s.%s.%s/%s-%s', [Copy(D, 1, 2), Copy(D, 3, 3), Copy(D, 6, 3), Copy(D, 9, 4), Copy(D, 13, 2)])
  else if Length(D) = 11 then
    Result := Format('CPF %s.%s.%s-%s', [Copy(D, 1, 3), Copy(D, 4, 3), Copy(D, 7, 3), Copy(D, 10, 2)])
  else
    Result := D;
end;

function TSession.CompanyId: string;
begin
  Result := Str('company.id');
end;

function TSession.CompanyName: string;
begin
  Result := Str('company.tradeName');
end;

function TSession.StoreId: string;
begin
  if FDb = nil then
    Exit('');
  Result := FDb.Meta('store_id');
end;

function TSession.StoreName: string;
var
  Store: TStoreInfo;
begin
  Result := '';
  for Store in FStores do
    if Store.Id = StoreId then
      Exit(Store.Name);
end;

end.
