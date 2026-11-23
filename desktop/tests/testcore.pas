{ The tests of the base of the desktop (docs/12 §8): the UUIDv7, the local database and its
  migrations, the DPAPI, the problems of the API and the high DPI rules of the forms. }
unit testCore;

{$mode objfpc}{$H+}

interface

uses
  Classes, SysUtils, fpcunit, testregistry;

type
  TUuidTest = class(TTestCase)
  published
    procedure TheFormatIsAVersion7;
    procedure TheIdsSortInTheOrderTheyWereMade;
    procedure TheTimeIsTheMillisecondsOfUnix;
  end;

  TDbTest = class(TTestCase)
  private
    FDir: string;
  protected
    procedure SetUp; override;
    procedure TearDown; override;
  published
    procedure TheMigrationsRunOnce;
    procedure TheMetaKeepsValues;
    procedure ANewerDatabaseIsRefused;
  end;

  TDpapiTest = class(TTestCase)
  published
    procedure ASecretComesBackAsItWas;
    procedure ASealedSecretIsNotTheText;
    procedure ATamperedSecretIsRefused;
  end;

  TApiErrorTest = class(TTestCase)
  published
    procedure TheProblemGivesTheCodeAndTheFields;
    procedure AnAnswerThatIsNotJsonStillFails;
    procedure TheQueryIsEncoded;
  end;

  TConfigTest = class(TTestCase)
  published
    procedure OnlyACompanyIdBecomesAFile;
  end;

  { docs/12 §6: every form at 96 DPI and scaled; the project Per-Monitor V2. }
  THighDpiTest = class(TTestCase)
  published
    procedure EveryFormIsDesignedAt96Dpi;
    procedure TheProjectIsPerMonitorV2;
  end;

{ A temporary folder for a test (removed by the caller). }
function TempDir: string;
procedure RemoveDir(const Dir: string);
{ The folder desktop/ (the tests run from desktop/tests/bin/...). }
function DesktopDir: string;

implementation

uses
  FileUtil, uUuid, uDb, uSchema, uDpapi, uApi, uConfig;

function TempDir: string;
begin
  Result := IncludeTrailingPathDelimiter(GetTempDir) + 'decisao-desktop-' + NewUuidV7 + PathDelim;
  ForceDirectories(Result);
end;

procedure RemoveDir(const Dir: string);
begin
  DeleteDirectory(Dir, False);
end;

function DesktopDir: string;
begin
  Result := ExtractFilePath(ParamStr(0));
  while (Result <> '') and not FileExists(Result + 'decisao.lpi') do
  begin
    if ExtractFileDir(ExcludeTrailingPathDelimiter(Result)) = ExcludeTrailingPathDelimiter(Result) then
      raise Exception.Create('desktop/ não encontrado acima dos testes');
    Result := IncludeTrailingPathDelimiter(ExtractFileDir(ExcludeTrailingPathDelimiter(Result)));
  end;
end;

{ TUuidTest }

procedure TUuidTest.TheFormatIsAVersion7;
var
  I: Integer;
  Id: string;
begin
  for I := 1 to 200 do
  begin
    Id := NewUuidV7;
    AssertTrue('v7: ' + Id, IsUuidV7(Id));
  end;
  AssertFalse(IsUuidV7('0192f5e0-1234-4abc-8def-0123456789ab'));
  AssertFalse(IsUuidV7('0192F5E0-1234-7ABC-8DEF-0123456789AB'));
  AssertFalse(IsUuidV7('0192f5e0-1234-7abc-cdef-0123456789ab'));
end;

procedure TUuidTest.TheIdsSortInTheOrderTheyWereMade;
var
  Previous, Id: string;
  I: Integer;
begin
  Previous := NewUuidV7;
  for I := 1 to 5000 do
  begin
    Id := NewUuidV7;
    AssertTrue(Format('%s > %s', [Id, Previous]), Id > Previous);
    Previous := Id;
  end;
end;

procedure TUuidTest.TheTimeIsTheMillisecondsOfUnix;
var
  Id: string;
begin
  Id := UuidToString(UuidV7Bytes(1763870000123, $ABC));
  AssertEquals(1763870000123, UuidV7Time(Id));
  AssertEquals('7abc', Copy(Id, 15, 4));
  AssertTrue(IsUuidV7(Id));
end;

{ TDbTest }

procedure TDbTest.SetUp;
begin
  FDir := TempDir;
end;

procedure TDbTest.TearDown;
begin
  RemoveDir(FDir);
end;

procedure TDbTest.TheMigrationsRunOnce;
var
  Db: TLocalDb;
begin
  Db := TLocalDb.Create(FDir + 'a.db');
  try
    AssertEquals(Length(Migrations), Db.SchemaVersion);
    Db.Execute('INSERT INTO outbox (id, kind, entity_id, body, created_at) VALUES (:id, :kind, :entity, :body, :at)',
      ['id', NewUuidV7, 'kind', 'sale', 'entity', NewUuidV7, 'body', '{}', 'at', '2026-11-23T10:00:00Z']);
  finally
    Db.Free;
  end;
  // Opened again: nothing runs twice, the row is there
  Db := TLocalDb.Create(FDir + 'a.db');
  try
    AssertEquals(Length(Migrations), Db.SchemaVersion);
    with Db.Query('SELECT count(*) FROM outbox WHERE status = ''pending''') do
      try
        Open;
        AssertEquals(1, Fields[0].AsInteger);
        Close;
      finally
        Free;
      end;
  finally
    Db.Free;
  end;
end;

procedure TDbTest.TheMetaKeepsValues;
var
  Db: TLocalDb;
begin
  Db := TLocalDb.Create(FDir + 'b.db');
  try
    AssertEquals('padrão', Db.Meta('store_id', 'padrão'));
    Db.SetMeta('store_id', 'loja-ção');
    Db.SetMeta('store_id', 'loja-sul');
    AssertEquals('loja-sul', Db.Meta('store_id'));
    Db.DeleteMeta('store_id');
    AssertEquals('', Db.Meta('store_id'));
  finally
    Db.Free;
  end;
end;

procedure TDbTest.ANewerDatabaseIsRefused;
var
  Db: TLocalDb;
begin
  Db := TLocalDb.Create(FDir + 'c.db');
  try
    Db.SetMeta('schema_version', '999');
  finally
    Db.Free;
  end;
  try
    TLocalDb.Create(FDir + 'c.db').Free;
    Fail('a database of a newer app was opened');
  except
    on E: Exception do
      AssertTrue(E.Message, Pos('mais nova', E.Message) > 0);
  end;
end;

{ TDpapiTest }

procedure TDpapiTest.ASecretComesBackAsItWas;
begin
  AssertEquals('q3Jk-çãõ-token', Unseal(Seal('q3Jk-çãõ-token')));
  AssertEquals('', Unseal(Seal('')));
end;

procedure TDpapiTest.ASealedSecretIsNotTheText;
begin
  AssertEquals(0, Pos('q3Jk', Seal('q3Jk-refresh')));
  // The same text sealed twice is not the same (a random salt in each)
  AssertFalse(Seal('q3Jk') = Seal('q3Jk'));
end;

procedure TDpapiTest.ATamperedSecretIsRefused;
var
  Sealed: string;
begin
  Sealed := Seal('q3Jk-refresh');
  Sealed[20] := Chr(Ord(Sealed[20]) xor 1);
  try
    Unseal(Sealed);
    Fail('a tampered secret was opened');
  except
    on E: Exception do
      AssertFalse(E is EAssertionFailedError);
  end;
end;

{ TApiErrorTest }

procedure TApiErrorTest.TheProblemGivesTheCodeAndTheFields;
var
  E: EApiError;
begin
  E := EApiError.CreateProblem(422, '{"type":"https://decisao.net/errors/validation_error","status":422,' +
    '"code":"validation_error","detail":"Um ou mais campos são inválidos.","requestId":"6a1f",' +
    '"errors":{"document":["CNPJ inválido."],"items[0].quantity":["deve ser maior que 0","obrigatório"]}}');
  try
    AssertEquals(422, E.Status);
    AssertEquals('validation_error', E.Code);
    AssertEquals('Um ou mais campos são inválidos.', E.Message);
    AssertEquals('6a1f', E.RequestId);
    AssertEquals(3, E.Fields.Count);
    AssertEquals('CNPJ inválido.', E.Fields.Values['document']);
    AssertEquals('items[0].quantity=obrigatório', E.Fields[2]);
  finally
    E.Free;
  end;
end;

procedure TApiErrorTest.AnAnswerThatIsNotJsonStillFails;
var
  E: EApiError;
begin
  E := EApiError.CreateProblem(502, '<html>Bad gateway</html>');
  try
    AssertEquals(502, E.Status);
    AssertEquals('', E.Code);
    AssertEquals('A API respondeu 502.', E.Message);
  finally
    E.Free;
  end;
end;

procedure TApiErrorTest.TheQueryIsEncoded;
begin
  AssertEquals('caf%C3%A9%20com%20leite%26a%3Db', UrlEncode('café com leite&a=b'));
  AssertEquals('PV-000123_x.y~z', UrlEncode('PV-000123_x.y~z'));
end;

{ TConfigTest }

procedure TConfigTest.OnlyACompanyIdBecomesAFile;
var
  Config: TAppConfig;
  Dir: string;
begin
  AssertTrue(IsCompanyId('11222333000181'));
  AssertTrue(IsCompanyId('12ABC34501DE35'));
  AssertTrue(IsCompanyId('12345678909'));
  AssertFalse(IsCompanyId('..\..\windows'));
  AssertFalse(IsCompanyId('11222333000181.db'));
  AssertFalse(IsCompanyId('12abc34501de35'));
  Dir := TempDir;
  Config := TAppConfig.Create(Dir);
  try
    AssertEquals(Dir + '11222333000181.db', Config.DatabaseFile('11222333000181'));
    try
      Config.DatabaseFile('..\x');
      Fail('a path became a database');
    except
      on E: Exception do
        AssertFalse(E is EAssertionFailedError);
    end;
    Config.LastCompany := '..\x';
    AssertEquals('', Config.LastCompany);
  finally
    Config.Free;
    RemoveDir(Dir);
  end;
end;

{ THighDpiTest }

procedure THighDpiTest.EveryFormIsDesignedAt96Dpi;
var
  Files: TStringList;
  Lfm: TStringList;
  FileName, Line, Name: string;
begin
  Files := FindAllFiles(DesktopDir + 'src', '*.lfm', True);
  Lfm := TStringList.Create;
  try
    AssertTrue('no .lfm found', Files.Count >= 2);
    for FileName in Files do
    begin
      Lfm.LoadFromFile(FileName);
      Name := ExtractFileName(FileName);
      for Line in Lfm do
      begin
        if Pos('DesignTimePPI = ', Line) > 0 then
          AssertEquals(Name + ': designed at another DPI', 'DesignTimePPI = 96', Trim(Line));
        AssertFalse(Name + ': Scaled = False', Trim(Line) = 'Scaled = False');
      end;
    end;
  finally
    Lfm.Free;
    Files.Free;
  end;
end;

procedure THighDpiTest.TheProjectIsPerMonitorV2;
var
  Lpi: TStringList;
begin
  Lpi := TStringList.Create;
  try
    Lpi.LoadFromFile(DesktopDir + 'decisao.lpi');
    AssertTrue('manifest', Pos('<DpiAware Value="True/PM_V2"/>', Lpi.Text) > 0);
    AssertTrue('LCL scaling', Pos('<Scaled Value="True"/>', Lpi.Text) > 0);
  finally
    Lpi.Free;
  end;
end;

initialization
  RegisterTests([TUuidTest, TDbTest, TDpapiTest, TApiErrorTest, TConfigTest, THighDpiTest]);

end.
