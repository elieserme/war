{ Where the app keeps its files and its few settings (docs/12 §1, §7): the folder
  %LOCALAPPDATA%\decisao\desktop, with config.ini (the address of the API, the last company) and one
  SQLite file per company. }
unit uConfig;

{$mode objfpc}{$H+}

interface

const
  DefaultApiUrl = 'https://api.decisao.net/v1';

type
  TAppConfig = class
  private
    FDir: string;
    function Ini(const Section, Key, Default: string): string;
    procedure SetIni(const Section, Key, Value: string);
    function GetApiUrl: string;
    procedure SetApiUrl(const Value: string);
    function GetLastCompany: string;
    procedure SetLastCompany(const Value: string);
    function GetStation: string;
    function GetPrinter: string;
    function GetUpdateFeed: string;
  public
    { Dir '' is the folder of the user; the tests pass a temporary one. }
    constructor Create(const Dir: string = '');
    function DatabaseFile(const CompanyId: string): string;
    function RootsFile: string;
    property Dir: string read FDir;
    { The base of the API, with /v1 (DECISAO_API_URL overrides it, for the tests and the developer). }
    property ApiUrl: string read GetApiUrl write SetApiUrl;
    { The company of the last session, opened first (also offline). }
    property LastCompany: string read GetLastCompany write SetLastCompany;
    { The number of this computer in the provisional codes of its sales (D03-000124): two digits,
      [pos] station in config.ini, 01 when not set. Each computer of a store gets its own. }
    property Station: string read GetStation;
    { The printer of the receipts ([pos] printer), '' for the default one of Windows. }
    property ReceiptPrinter: string read GetPrinter;
    { The manifest of the updates (docs/12 §11): DECISAO_UPDATE_FEED, else [update] feed, else the
      latest release on GitHub; "off" turns the check off (a computer updated by its IT). }
    property UpdateFeed: string read GetUpdateFeed;
  end;

{ The id of a company is its CNPJ or CPF, digits and capital letters only: anything else is refused
  before it becomes a file name. }
function IsCompanyId(const Id: string): Boolean;

implementation

uses
  SysUtils, IniFiles, uUpdate;

function IsCompanyId(const Id: string): Boolean;
var
  C: Char;
begin
  Result := (Length(Id) = 11) or (Length(Id) = 14);
  for C in Id do
    if not (C in ['0'..'9', 'A'..'Z']) then
      Exit(False);
end;

constructor TAppConfig.Create(const Dir: string);
begin
  if Dir <> '' then
    FDir := IncludeTrailingPathDelimiter(Dir)
  else
    FDir := IncludeTrailingPathDelimiter(GetEnvironmentVariable('LOCALAPPDATA')) + 'decisao\desktop\';
  ForceDirectories(FDir);
end;

function TAppConfig.Ini(const Section, Key, Default: string): string;
var
  F: TIniFile;
begin
  F := TIniFile.Create(FDir + 'config.ini');
  try
    Result := F.ReadString(Section, Key, Default);
  finally
    F.Free;
  end;
end;

procedure TAppConfig.SetIni(const Section, Key, Value: string);
var
  F: TIniFile;
begin
  F := TIniFile.Create(FDir + 'config.ini');
  try
    F.WriteString(Section, Key, Value);
  finally
    F.Free;
  end;
end;

function TAppConfig.GetApiUrl: string;
begin
  Result := GetEnvironmentVariable('DECISAO_API_URL');
  if Result = '' then
    Result := Ini('api', 'url', DefaultApiUrl);
  while (Result <> '') and (Result[Length(Result)] = '/') do
    SetLength(Result, Length(Result) - 1);
end;

procedure TAppConfig.SetApiUrl(const Value: string);
begin
  SetIni('api', 'url', Trim(Value));
end;

function TAppConfig.GetLastCompany: string;
begin
  Result := Ini('session', 'company', '');
  if not IsCompanyId(Result) then
    Result := '';
end;

procedure TAppConfig.SetLastCompany(const Value: string);
begin
  SetIni('session', 'company', Value);
end;

function TAppConfig.GetStation: string;
var
  N: Integer;
begin
  N := StrToIntDef(Trim(Ini('pos', 'station', '1')), 1);
  if (N < 1) or (N > 99) then
    N := 1;
  Result := Format('%.2d', [N]);
end;

function TAppConfig.GetUpdateFeed: string;
begin
  Result := Trim(GetEnvironmentVariable('DECISAO_UPDATE_FEED'));
  if Result = '' then
    Result := Trim(Ini('update', 'feed', ''));
  if Result = '' then
    Result := DefaultFeed
  else if SameText(Result, 'off') then
    Result := '';
end;

function TAppConfig.GetPrinter: string;
begin
  Result := Trim(Ini('pos', 'printer', ''));
end;

function TAppConfig.DatabaseFile(const CompanyId: string): string;
begin
  if not IsCompanyId(CompanyId) then
    raise Exception.CreateFmt('Empresa inválida: %s', [CompanyId]);
  Result := FDir + CompanyId + '.db';
end;

function TAppConfig.RootsFile: string;
begin
  Result := FDir + 'roots.pem';
end;

end.
