import { useState } from 'react'
import DeviceList from './components/DeviceList'
import DeviceHealthChart from './components/DeviceHealthChart'
import Footer from './components/Footer'
import type { Device } from './api/watchdog'
import './App.css'

/**
 * Watchdog dashboard shell for Health Guardian: a device list on the left and
 * the selected device's health chart on the right. The footer disclaimer is
 * always visible.
 */
function App() {
  const [selectedDevice, setSelectedDevice] = useState<Device | null>(null)

  return (
    <div className="wd-app">
      <header className="wd-header">
        <h1>Watchdog for Ring</h1>
        <p className="wd-subtitle">Health Guardian — device status and history</p>
      </header>

      <main className="wd-main">
        <section className="wd-panel wd-panel-devices" aria-label="Devices">
          <h2>Devices</h2>
          <DeviceList
            selectedDeviceId={selectedDevice?.id ?? null}
            onSelect={setSelectedDevice}
          />
        </section>

        <section className="wd-panel wd-panel-chart" aria-label="Health history">
          {selectedDevice ? (
            <DeviceHealthChart
              deviceId={selectedDevice.id}
              deviceName={selectedDevice.name}
            />
          ) : (
            <p className="wd-status">Select a device to see its health history.</p>
          )}
        </section>
      </main>

      <Footer />
    </div>
  )
}

export default App
