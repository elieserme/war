#!/bin/bash
sudo apt-get update
sudo apt-get install build-essential make python3-dev pkg-config libjpeg-dev zlib1g-dev gettext unzip dos2unix -y

# oh-my-posh
curl -s https://ohmyposh.dev/install.sh | bash -s -- -d
oh-my-posh init bash --config $HOME/.cache/oh-my-posh/themes/agnoster.omp.json
echo 'export PATH=$PATH:$HOME/.local/bin' >> ~/.bashrc
echo 'eval "$(oh-my-posh init bash)"' >> ~/.bashrc
source ~/.bashrc

# ble.sh
git clone --recursive --depth 1 --shallow-submodules https://github.com/akinomyoga/ble.sh.git
make -C ble.sh install PREFIX=~/.local
echo 'source -- ~/.local/share/blesh/ble.sh' >> ~/.bashrc
rm -rf ble.sh

# gh 
(type -p wget >/dev/null || (sudo apt update && sudo apt install wget -y)) \
	&& sudo mkdir -p -m 755 /etc/apt/keyrings \
	&& out=$(mktemp) && wget -nv -O$out https://cli.github.com/packages/githubcli-archive-keyring.gpg \
	&& cat $out | sudo tee /etc/apt/keyrings/githubcli-archive-keyring.gpg > /dev/null \
	&& sudo chmod go+r /etc/apt/keyrings/githubcli-archive-keyring.gpg \
	&& sudo mkdir -p -m 755 /etc/apt/sources.list.d \
	&& echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/githubcli-archive-keyring.gpg] https://cli.github.com/packages stable main" | sudo tee /etc/apt/sources.list.d/github-cli.list > /dev/null \
	&& sudo apt update \
	&& sudo apt install gh -y
git config --global user.name "Elieser"
git config --global user.email "eliesermorais@gmail.com"
git config --global init.defaultBranch main
git config --global pull.rebase false
git config --global color.ui always

# mise
curl -fsSL https://mise.run | sh
ACTIVATION_LINE='eval "$(~/.local/bin/mise activate bash)"'
if ! grep -qxF "$ACTIVATION_LINE" ~/.bashrc 2>/dev/null; then
  echo "Adding mise activation to ~/.bashrc..."
  printf '\n%s\n' "$ACTIVATION_LINE" >> ~/.bashrc
fi
source ~/.bashrc
mise use -g usage

# uv
curl -LsSf https://astral.sh/uv/install.sh | sh

# site download script
sudo tee /usr/local/bin/site-download > /dev/null << YZS1
#!/bin/bash
wget --mirror --convert-links --adjust-extension --page-requisites --no-parent -r -erobots=off --user-agent="Mozilla/5.0 (X11; Fedora; Linux x86_64; rv:52.0) Gecko/20100101 Firefox/52.0" \$1
YZS1
sudo chmod +x /usr/local/bin/site-download

# ia
curl -fsSL https://claude.ai/install.sh | bash
curl -fsSL https://opencode.ai/v2/install | bash
curl -fsSL https://antigravity.google/cli/install.sh | bash
curl -fsSL https://github.com/akitaonrails/ai-memory/releases/latest/download/install.sh | sh
ai-memory setup

# python config
cat >> ~/.bashrc << EZS3
export PYTHONDONTWRITEBYTECODE=1
export PYTHONUTF8=1
EZS3
sudo apt-get install locales -y
sudo locale-gen en_US.UTF-8
sudo dpkg-reconfigure locales
