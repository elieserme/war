{ The session against a fake API (docs/12 §5.1, §8): the sign in with and without the two steps,
  the company and the store, the refresh token kept sealed, the resume online, offline (no network)
  and after the session was revoked, and the refresh when the access token expires. }
unit testSession;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpcunit, testregistry, uConfig, uSession, testFakeApi;

type
  TSessionTest = class(TTestCase)
  private
    FDir: string;
    FApi: TFakeApi;
    FConfig: TAppConfig;
    function NewSession: TSession;
    procedure SignInWithStore(Session: TSession);
  protected
    procedure SetUp; override;
    procedure TearDown; override;
  published
    procedure SignInKeepsTheSessionSealed;
    procedure AWrongPasswordIsRefused;
    procedure TheTwoStepsAskForTheCode;
    procedure TheStoresAreTheActiveOnes;
    procedure AnotherCompanyOpensItsOwnDatabase;
    procedure TheSessionResumesOnline;
    procedure WithoutNetworkItResumesOffline;
    procedure ARevokedSessionAsksToSignIn;
    procedure AnExpiredTokenIsRefreshedOnce;
    procedure SignOutForgetsTheToken;
  end;

implementation

uses
  fpjson, testCore, uApi, uDpapi, uDb;

procedure TSessionTest.SetUp;
begin
  FDir := TempDir;
  FApi := TFakeApi.Create;
  FConfig := TAppConfig.Create(FDir);
  FConfig.ApiUrl := FApi.Url;
end;

procedure TSessionTest.TearDown;
begin
  FConfig.Free;
  FApi.Free;
  RemoveDir(FDir);
end;

function TSessionTest.NewSession: TSession;
begin
  Result := TSession.Create(FConfig);
end;

procedure TSessionTest.SignInWithStore(Session: TSession);
begin
  AssertTrue(Session.SignIn('dono@loja.test', 'senha123') = srSignedIn);
  Session.LoadStores;
  Session.SelectStore('s2');
end;

procedure TSessionTest.SignInKeepsTheSessionSealed;
var
  Session: TSession;
  Sealed: string;
begin
  Session := NewSession;
  try
    SignInWithStore(Session);
    AssertTrue(Session.Online);
    AssertEquals('11222333000181', Session.CompanyId);
    AssertEquals('Helena Duarte', Session.UserName);
    AssertEquals('Loja Sul', Session.StoreName);
    AssertTrue(Session.Can('sales.create'));
    AssertEquals('11222333000181', FConfig.LastCompany);
    // The refresh token on the disk is sealed, never the text
    Sealed := Session.Db.Meta('refresh_token');
    AssertTrue(Sealed <> '');
    AssertEquals(0, Pos(FApi.CurrentRefresh, Sealed));
    AssertEquals(FApi.CurrentRefresh, Unseal(Sealed));
    AssertEquals(0, Pos('accessToken', Session.Db.Meta('auth')));
  finally
    Session.Free;
  end;
end;

procedure TSessionTest.AWrongPasswordIsRefused;
var
  Session: TSession;
begin
  Session := NewSession;
  try
    try
      Session.SignIn('dono@loja.test', 'errada');
      Fail('signed in with a wrong password');
    except
      on E: EApiError do
      begin
        AssertEquals(401, E.Status);
        AssertEquals('invalid_credentials', E.Code);
      end;
    end;
    AssertFalse(Session.SignedIn);
  finally
    Session.Free;
  end;
end;

procedure TSessionTest.TheTwoStepsAskForTheCode;
var
  Session: TSession;
begin
  Session := NewSession;
  try
    AssertTrue(Session.SignIn('mfa@loja.test', 'qualquer') = srMfaRequired);
    AssertFalse(Session.SignedIn);
    try
      Session.VerifyMfa('000000');
      Fail('a wrong code was taken');
    except
      on E: EApiError do
        AssertEquals('invalid_code', E.Code);
    end;
    Session.VerifyMfa(' 123456 ');
    AssertTrue(Session.SignedIn);
  finally
    Session.Free;
  end;
end;

procedure TSessionTest.TheStoresAreTheActiveOnes;
var
  Session: TSession;
begin
  Session := NewSession;
  try
    AssertTrue(Session.SignIn('dono@loja.test', 'senha123') = srSignedIn);
    AssertEquals(2, Length(Session.LoadStores));
    AssertEquals('Loja Centro', Session.Stores[0].Name);
    try
      Session.SelectStore('s3');
      Fail('an inactive store was taken');
    except
      on E: Exception do
        AssertFalse(E is EAssertionFailedError);
    end;
  finally
    Session.Free;
  end;
end;

procedure TSessionTest.AnotherCompanyOpensItsOwnDatabase;
var
  Session: TSession;
  Companies: TStringList;
begin
  Session := NewSession;
  try
    SignInWithStore(Session);
    Companies := Session.Companies;
    try
      AssertEquals(2, Companies.Count);
      AssertEquals('44555666000172', Companies.Names[1]);
    finally
      Companies.Free;
    end;
    Session.SwitchCompany('44555666000172');
    AssertEquals('44555666000172', Session.CompanyId);
    AssertEquals('44555666000172', Session.Db.Meta('company_id'));
    // The store of the other company is not this one's
    AssertEquals('', Session.StoreId);
    AssertTrue(FileExists(FDir + '11222333000181.db'));
    AssertTrue(FileExists(FDir + '44555666000172.db'));
  finally
    Session.Free;
  end;
end;

procedure TSessionTest.TheSessionResumesOnline;
var
  Session: TSession;
  Before: string;
begin
  Session := NewSession;
  try
    SignInWithStore(Session);
    Before := FApi.CurrentRefresh;
  finally
    Session.Free;
  end;
  Session := NewSession;
  try
    AssertTrue(Session.Resume = rrOnline);
    AssertEquals('Loja Sul', Session.StoreName);
    AssertEquals('Helena Duarte', Session.UserName);
    // The refresh rotated, and the new one is the one kept
    AssertFalse(Before = FApi.CurrentRefresh);
    AssertEquals(FApi.CurrentRefresh, Unseal(Session.Db.Meta('refresh_token')));
  finally
    Session.Free;
  end;
end;

procedure TSessionTest.WithoutNetworkItResumesOffline;
var
  Session: TSession;
begin
  Session := NewSession;
  try
    SignInWithStore(Session);
  finally
    Session.Free;
  end;
  // The API goes away: nothing listens on that port
  FreeAndNil(FApi);
  Session := NewSession;
  try
    AssertTrue(Session.Resume = rrOffline);
    AssertFalse(Session.Online);
    AssertEquals('Helena Duarte', Session.UserName);
    AssertEquals('Loja Sul', Session.StoreName);
    AssertTrue(Session.Can('sales.create'));
    // The token was not lost: it is used when the network comes back
    AssertTrue(Session.Db.Meta('refresh_token') <> '');
  finally
    Session.Free;
  end;
  FApi := TFakeApi.Create;
end;

procedure TSessionTest.ARevokedSessionAsksToSignIn;
var
  Session: TSession;
begin
  Session := NewSession;
  try
    SignInWithStore(Session);
  finally
    Session.Free;
  end;
  FApi.RefuseRefresh := True;
  Session := NewSession;
  try
    AssertTrue(Session.Resume = rrNone);
    AssertFalse(Session.SignedIn);
    AssertEquals('', Session.Db.Meta('refresh_token'));
  finally
    Session.Free;
  end;
end;

procedure TSessionTest.AnExpiredTokenIsRefreshedOnce;
var
  Session: TSession;
  Me: TJSONData;
begin
  Session := NewSession;
  try
    SignInWithStore(Session);
    FApi.ExpireAccess;
    Me := Session.Api.Get('/auth/me');
    try
      AssertEquals('Helena Duarte', Me.FindPath('user.name').AsString);
    finally
      Me.Free;
    end;
    AssertEquals(1, FApi.Refreshes);
    AssertEquals(FApi.CurrentRefresh, Unseal(Session.Db.Meta('refresh_token')));
  finally
    Session.Free;
  end;
end;

procedure TSessionTest.SignOutForgetsTheToken;
var
  Session: TSession;
begin
  Session := NewSession;
  try
    SignInWithStore(Session);
    Session.SignOut;
    AssertFalse(Session.SignedIn);
    AssertEquals('', Session.Db.Meta('refresh_token'));
  finally
    Session.Free;
  end;
  Session := NewSession;
  try
    AssertTrue(Session.Resume = rrNone);
  finally
    Session.Free;
  end;
end;

initialization
  RegisterTest(TSessionTest);

end.
