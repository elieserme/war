#!/bin/bash

# Update the apt package index and install packages to allow apt to use a repository over HTTPS
sudo apt update

sudo apt install -y \
  apt-transport-https \
  ca-certificates \
  curl

# Add Docker's official GPG key and add read permission to everyone.
sudo curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc
sudo chmod a+r /etc/apt/keyrings/docker.asc

# Add a the docker repository by creating a docker.list file in /etc/apt/sources.list.d directory
# shellcheck disable=SC2027
# shellcheck disable=SC2046
# shellcheck disable=SC1091
echo \
  "deb [arch="$(dpkg --print-architecture)" signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/debian \
  "$(. /etc/os-release && echo "$VERSION_CODENAME")" stable" | \
  sudo tee /etc/apt/sources.list.d/docker.list > /dev/null

# Install docker with the docker compose and the buildx plugin.
# More info on buildx here: https://github.com/docker/buildx
sudo apt update && \
  sudo apt install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin

# Add yourself to the docker group so you can run docker commands
# without sudo
# shellcheck disable=SC2086
sudo adduser $USER docker

# Allow redis to use more memory
sudo touch /etc/sysctl.d/99-custom.conf
echo 'vm.overcommit_memory = 1' | sudo tee -a /etc/sysctl.d/99-custom.conf

# Cloudflare tunnel limits
echo 'net.core.rmem_max=7500000' | sudo tee -a /etc/sysctl.d/99-custom.conf
echo 'net.core.wmem_max=7500000' | sudo tee -a /etc/sysctl.d/99-custom.conf
echo 'net.ipv4.ping_group_range=0 2000000' | sudo tee -a /etc/sysctl.d/99-custom.conf

# Allow unpriviledged ports for cloudflare tunnel
echo 'net.ipv4.ip_unprivileged_port_start=0' | sudo tee -a /etc/sysctl.d/99-custom.conf

# Disk write cache can cause data loss in case of power failure, so we disable it.
# sudo apt install -y hdparm dos2unix
# sudo tee -a /etc/hdparm.conf > /dev/null << EOL
# /dev/sda {
#   write_cache = off
# }
# EOL
# sudo hdparm -W /dev/sda

# Firewall
# sudo apt install -y ufw
# sudo ufw allow ssh
# sudo ufw default deny incoming
# sudo ufw default allow outgoing
# yes | sudo ufw enable
# sudo ufw status

# Disable root login
echo 'PermitRootLogin no' | sudo tee -a /etc/ssh/sshd_config

# Watchdog is a service that can automatically reboot the server if it becomes unresponsive. This can be useful for servers that are running critical applications and need to be available at all times.
sudo apt-get -y install watchdog btop

# SUDO without password
# sudo usermod -aG sudo "$USER"
sudo tee -a /etc/sudoers > /dev/null << EOL
$USER ALL=(ALL) NOPASSWD:ALL
EOL