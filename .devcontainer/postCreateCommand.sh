#!/bin/bash

# git configuration
git config --global pull.rebase false
git config --global color.ui always

# update and install packages
sudo apt update
sudo apt install gawk -y
sudo apt install build-essential -y

# mise installation
curl https://mise.run | sh
echo "eval \"\$($HOME/.local/bin/mise activate bash)\"" >> ~/.bashrc

# starship prompt installation
curl -sS https://starship.rs/install.sh | sh -s -- -b ~/.local/bin -y
# shellcheck disable=SC2016
echo 'eval "$(starship init bash)"' >> ~/.bashrc

# ble.sh installation
git clone --recursive --depth 1 --shallow-submodules https://github.com/akinomyoga/ble.sh.git
make -C ble.sh install PREFIX=~/.local
echo 'source -- ~/.local/share/blesh/ble.sh' >> ~/.bashrc
rm -rf ble.sh

# reload bashrc
# shellcheck disable=SC1090
source ~/.bashrc