<# Windows ENV --------------------------------------------------- #>
# delete dist dir
Get-Childitem -Path dist -Recurse | Remove-Item -Recurse -Force -Confirm:$False
Get-Childitem -Path ../../website/static/cache -Recurse | Remove-Item -Recurse -Force -Confirm:$False
# instala o yarn
npm install --global npm@latest
npm install --global yarn
npm install --global gulp-cli
# install dependencies
yarn
# build
yarn build
# copy dist to website
New-Item -ItemType Directory -Force -Name ../../website/static/cache/assets
New-Item -ItemType Directory -Force -Name ../../website/static/cache/audio
New-Item -ItemType Directory -Force -Name ../../website/static/cache/fonts
New-Item -ItemType Directory -Force -Name ../../website/static/cache/images
New-Item -ItemType Directory -Force -Name ../../website/static/cache/vendor
New-Item -ItemType Directory -Force -Name ../../website/static/cache/video
Copy-Item -Path dist/assets/* -Destination ../../website/static/cache/assets -Recurse
Copy-Item -Path dist/audio/*  -Destination ../../website/static/cache/audio  -Recurse
Copy-Item -Path dist/fonts/*  -Destination ../../website/static/cache/fonts  -Recurse
Copy-Item -Path dist/images/* -Destination ../../website/static/cache/images -Recurse
Copy-Item -Path dist/vendor/* -Destination ../../website/static/cache/vendor -Recurse
Copy-Item -Path dist/video/*  -Destination ../../website/static/cache/video  -Recurse