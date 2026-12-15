#!/bin/sh
# /usr/bin/rhi-cli from the .deb and .rpm packages (#329): runs rhi-cli, installed beside RHI in /opt/rhi-linux.
# No PATH or LD_LIBRARY_PATH changes, the same rule as /usr/bin/rhi-linux.
exec /opt/rhi-linux/rhi-cli "$@"
