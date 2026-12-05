package libbox

import (
	"context"
	"fmt"
	"time"

	box "github.com/sagernet/sing-box"
	"github.com/sagernet/sing-box/adapter"
	"github.com/sagernet/sing-box/common/urltest"
	"github.com/sagernet/sing-box/option"
	tun "github.com/sagernet/sing-tun"
	"github.com/sagernet/sing/common/logger"
	"github.com/sagernet/sing/service"
)

type probePlatform struct{ platformInterfaceStub }

func (*probePlatform) CreateDefaultInterfaceMonitor(logger.Logger) tun.DefaultInterfaceMonitor {
	return &probeInterfaceMonitor{}
}

// The validation-only monitor refuses to start. A probe uses ordinary sockets
// without a TUN or interface auto-detection, so no monitoring is required.
type probeInterfaceMonitor struct{ interfaceMonitorStub }

func (*probeInterfaceMonitor) Start() error { return nil }
func (*probeInterfaceMonitor) Close() error { return nil }

// SimpleURLTest tests the actual configured outbound without creating a VPN.
// Call only while the app VPN is stopped, so the test cannot use another profile.
func SimpleURLTest(configContent string) (milliseconds int32, err error) {
	defer func() {
		if recover() != nil {
			milliseconds, err = 0, fmt.Errorf("latency test failed inside the VPN core")
		}
	}()
	ctx := baseContext(nil)
	options, err := parseConfig(ctx, configContent)
	if err != nil {
		return 0, err
	}
	options.Inbounds = nil
	options.Services = nil
	options.Experimental = nil
	options.Log = &option.LogOptions{Disabled: true}
	if options.Route != nil {
		options.Route.AutoDetectInterface = false
	}
	// This probe has no TUN and must not start Android's standalone package monitor.
	ctx = service.ContextWith[adapter.PlatformInterface](ctx, &probePlatform{})
	instance, err := box.New(box.Options{Context: ctx, Options: options})
	if err != nil {
		return 0, fmt.Errorf("probe_setup")
	}
	defer instance.Close()
	if err = instance.Start(); err != nil {
		return 0, fmt.Errorf("probe_setup")
	}
	outbound := instance.Outbound().Default()
	if outbound == nil || outbound.Type() == "direct" || outbound.Type() == "block" {
		return 0, fmt.Errorf("probe_no_tunnel")
	}
	for _, endpoint := range []string{
		"https://www.gstatic.com/generate_204",
		"https://www.cloudflare.com/cdn-cgi/trace",
	} {
		probe, cancel := context.WithTimeout(ctx, 8*time.Second)
		delay, probeErr := urltest.URLTest(probe, endpoint, outbound)
		cancel()
		if probeErr == nil {
			return int32(max(delay, 1)), nil
		}
	}
	return 0, fmt.Errorf("probe_unreachable")
}
