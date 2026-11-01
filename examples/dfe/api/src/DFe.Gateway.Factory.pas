unit DFe.Gateway.Factory;
{ Selects the fiscal backend at runtime (mock or ACBr). }

{$MODE DELPHI}{$H+}

interface

uses
  SysUtils, DFe.Config, DFe.Gateway;

function CreateNFeGateway(const AConfig: TDFeConfig): INFeGateway;
function CreateNFSeGateway(const AConfig: TDFeConfig): INFSeGateway;

implementation

uses
  DFe.Types
  {$IFDEF USE_ACBR}
  , DFe.Gateway.ACBrNFe, DFe.Gateway.ACBrNFSe
  {$ENDIF}
  ;

function CreateNFeGateway(const AConfig: TDFeConfig): INFeGateway;
begin
  {$IFDEF USE_ACBR}
  if AConfig.Backend = bkACBr then
  begin
    Result := TACBrNFeGateway.Create(AConfig);
    Exit;
  end;
  {$ELSE}
  if AConfig.Backend = bkACBr then
    raise Exception.Create(
      'DFE_BACKEND=acbr requires a binary built with -dUSE_ACBR');
  {$ENDIF}
  Result := TMockNFeGateway.Create(AConfig);
end;

function CreateNFSeGateway(const AConfig: TDFeConfig): INFSeGateway;
begin
  {$IFDEF USE_ACBR}
  if AConfig.Backend = bkACBr then
  begin
    Result := TACBrNFSeGateway.Create(AConfig);
    Exit;
  end;
  {$ELSE}
  if AConfig.Backend = bkACBr then
    raise Exception.Create(
      'DFE_BACKEND=acbr requires a binary built with -dUSE_ACBR');
  {$ENDIF}
  Result := TMockNFSeGateway.Create(AConfig);
end;

end.
