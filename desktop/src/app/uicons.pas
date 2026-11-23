{ The icons of the app (docs/12 §6): the Phosphor duotone PNG of res/icons.lrs (made by
  tools/icons.mjs), in image lists with every resolution, so the LCL picks the one of the DPI of the
  monitor (Scaled). Small is for 16 px at 96 DPI (menus, the status bar), Large for 24 px (the
  side menu). }
unit uIcons;

{$mode objfpc}{$H+}

interface

uses
  Classes, Controls;

type
  TAppIcon = (icCart, icWrench, icPackage, icQueue, icSynced, icOffline, icWarning, icSignOut,
    icStore, icUser, icRefresh, icBuilding, icKey);

const
  IconNames: array[TAppIcon] of string = ('cart', 'wrench', 'package', 'queue', 'synced', 'offline',
    'warning', 'signout', 'store', 'user', 'refresh', 'building', 'key');
  { The sizes rendered by tools/icons.mjs. }
  IconSizes: array[0..6] of Integer = (16, 20, 24, 32, 40, 48, 64);

function SmallIcons: TImageList;
function LargeIcons: TImageList;

implementation

uses
  SysUtils, Graphics, LResources;

var
  FSmall, FLarge: TImageList;

function Load(BaseSize: Integer): TImageList;
var
  Icon: TAppIcon;
  Size: Integer;
  Images: array of TCustomBitmap;
  Png: TPortableNetworkGraphic;
  I: Integer;
begin
  Result := TImageList.Create(nil);
  Result.Width := BaseSize;
  Result.Height := BaseSize;
  Result.Scaled := True;
  for Icon := Low(TAppIcon) to High(TAppIcon) do
  begin
    SetLength(Images, 0);
    try
      // From the base size up: 100% to 400% of the base, as far as there are images
      for Size in IconSizes do
        if Size >= BaseSize then
        begin
          Png := TPortableNetworkGraphic.Create;
          Png.LoadFromLazarusResource(Format('%s_%d', [IconNames[Icon], Size]));
          SetLength(Images, Length(Images) + 1);
          Images[High(Images)] := Png;
        end;
      Result.AddMultipleResolutions(Images);
    finally
      for I := 0 to High(Images) do
        Images[I].Free;
    end;
  end;
end;

function SmallIcons: TImageList;
begin
  if FSmall = nil then
    FSmall := Load(16);
  Result := FSmall;
end;

function LargeIcons: TImageList;
begin
  if FLarge = nil then
    FLarge := Load(24);
  Result := FLarge;
end;

initialization
  {$I ../../res/icons.lrs}

finalization
  FSmall.Free;
  FLarge.Free;

end.
